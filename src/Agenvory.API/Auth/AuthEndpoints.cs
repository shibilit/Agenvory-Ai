using System.ComponentModel.DataAnnotations;
using Agenvory.Application.Auth;
using Agenvory.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace Agenvory.API.Auth;

/// <summary>
/// Registering, signing in, refreshing and signing out.
/// </summary>
public static class AuthEndpoints
{
    /// <summary>
    /// The cookie the refresh token travels in.
    /// </summary>
    /// <remarks>
    /// httpOnly, so a cross-site scripting bug in the dashboard cannot read the
    /// long-lived credential — which is the whole reason the access token is short and
    /// this one is not kept anywhere script can reach.
    /// </remarks>
    public const string RefreshCookie = "agenvory_refresh";

    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);

        var group = routes.MapGroup("/api/v1/auth").WithTags("Auth").AllowAnonymous();

        group.MapPost("/register", async (
            RegisterRequest request,
            AuthenticationService auth,
            HttpContext http,
            IOptions<AuthOptions> options,
            CancellationToken cancellationToken) =>
        {
            if (Invalid(request, out var problem))
            {
                return problem;
            }

            var result = await auth.RegisterAsync(
                request.Email, request.Password, request.FullName,
                request.OrganizationName, cancellationToken);

            // Honours the same opt-in header as login. Hardcoding this to false left a
            // non-browser client able to register but with no refresh token, so its
            // first action after signing up had to be signing in again.
            return Complete(result, http, options.Value, WantsBodyToken(http));
        })
        .WithName("Register")
        .WithSummary("Creates an account and its first organization.");

        group.MapPost("/login", async (
            LoginRequest request,
            AuthenticationService auth,
            HttpContext http,
            IOptions<AuthOptions> options,
            CancellationToken cancellationToken) =>
        {
            if (Invalid(request, out var problem))
            {
                return problem;
            }

            var result = await auth.LoginAsync(
                request.Email, request.Password, request.OrganizationId, cancellationToken);

            return Complete(result, http, options.Value, WantsBodyToken(http));
        })
        .WithName("Login")
        .WithSummary("Signs in and returns an access token.");

        group.MapPost("/refresh", async (
            RefreshRequest? request,
            AuthenticationService auth,
            HttpContext http,
            IOptions<AuthOptions> options,
            CancellationToken cancellationToken) =>
        {
            // The cookie first: a browser has one and should not be sending the token
            // in a body it can read.
            var token = http.Request.Cookies[RefreshCookie] ?? request?.RefreshToken;

            if (string.IsNullOrWhiteSpace(token))
            {
                return Unauthorized("No refresh token was supplied.");
            }

            var result = await auth.RefreshAsync(
                token, request?.OrganizationId, cancellationToken);

            if (!result.Success)
            {
                // Clear the cookie on failure. Leaving a dead token in the browser means
                // every page load retries it and fails the same way.
                http.Response.Cookies.Delete(RefreshCookie);
            }

            return Complete(
                result, http, options.Value, wantsBodyToken: request?.RefreshToken is not null);
        })
        .WithName("Refresh")
        .WithSummary("Exchanges a refresh token for a new pair, rotating it.");

        group.MapPost("/logout", async (
            RefreshRequest? request,
            AuthenticationService auth,
            HttpContext http,
            CancellationToken cancellationToken) =>
        {
            var token = http.Request.Cookies[RefreshCookie] ?? request?.RefreshToken;

            if (!string.IsNullOrWhiteSpace(token))
            {
                await auth.LogoutAsync(token, cancellationToken);
            }

            http.Response.Cookies.Delete(RefreshCookie);

            // 204 whether or not anything was revoked. Signing out is not a place to
            // report whether the caller held a valid credential.
            return Results.NoContent();
        })
        .WithName("Logout")
        .WithSummary("Ends the current session.");

        // The authenticated half. Separate group, because everything above has to be
        // reachable without a token and nothing below should be.
        var me = routes.MapGroup("/api/v1/auth").WithTags("Auth").RequireAuthorization();

        me.MapGet("/me", (HttpContext http) =>
        {
            var userId = http.User.UserId();
            var organizationId = http.User.OrganizationId();

            // Both claims are written by this system's own issuer, so a token missing
            // one is malformed rather than merely unauthorized.
            if (userId is null || organizationId is null)
            {
                return Results.Problem(
                    title: "Malformed token.",
                    detail: "The access token is missing its subject or organization claim.",
                    statusCode: StatusCodes.Status401Unauthorized);
            }

            return Results.Ok(new AuthenticatedUserResponse(
                userId.Value,
                http.User.Email() ?? string.Empty,
                http.User.FindFirst("name")?.Value,
                organizationId.Value,
                http.User.OrganizationName() ?? string.Empty,
                http.User.Role() ?? string.Empty));
        })
        .WithName("CurrentUser")
        .WithSummary("The signed-in user and the organization this token is scoped to.");

        me.MapGet("/organizations", async (
            HttpContext http,
            IUserDirectory users,
            CancellationToken cancellationToken) =>
        {
            var userId = http.User.UserId();

            if (userId is null)
            {
                return Results.Unauthorized();
            }

            var memberships = await users.ListMembershipsAsync(userId.Value, cancellationToken);

            return Results.Ok(memberships
                .Select(m => new MembershipResponse(
                    m.OrganizationId, m.OrganizationName, m.Role.ToString()))
                .ToList());
        })
        .WithName("ListOrganizations")
        .WithSummary("Every organization the signed-in user belongs to.");

        me.MapPost("/logout-everywhere", async (
            HttpContext http,
            AuthenticationService auth,
            CancellationToken cancellationToken) =>
        {
            var userId = http.User.UserId();

            if (userId is null)
            {
                return Results.Unauthorized();
            }

            await auth.LogoutEverywhereAsync(userId.Value, cancellationToken);
            http.Response.Cookies.Delete(RefreshCookie);

            return Results.NoContent();
        })
        .WithName("LogoutEverywhere")
        .WithSummary("Revokes every session this user holds, in every organization.");

        return routes;
    }

    /// <summary>
    /// Whether to return the refresh token in the body rather than only as a cookie.
    /// </summary>
    /// <remarks>
    /// Opt-in through a header, so the default for a browser is the cookie it cannot
    /// read. A caller that cannot hold cookies — a script, a test — asks for it.
    /// </remarks>
    private static bool WantsBodyToken(HttpContext http) =>
        http.Request.Headers.TryGetValue("X-Agenvory-Token-In-Body", out var value)
        && string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

    private static IResult Complete(
        AuthResult result,
        HttpContext http,
        AuthOptions options,
        bool wantsBodyToken)
    {
        if (!result.Success)
        {
            // The status follows the kind of failure. Answering 401 to "that password is
            // too short" would send a signup form to a login page.
            if (result.Failure == AuthFailure.ChoiceRequired
                && result.Organizations is { Count: > 0 } organizations)
            {
                return Results.ValidationProblem(
                    new Dictionary<string, string[]>
                    {
                        ["organizationId"] = [result.Error ?? "Choose an organization."],
                    },
                    extensions: new Dictionary<string, object?>
                    {
                        ["organizations"] = organizations
                            .Select(m => new MembershipResponse(
                                m.OrganizationId, m.OrganizationName, m.Role.ToString()))
                            .ToList(),
                    });
            }

            if (result.Failure == AuthFailure.Invalid)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    [result.Field] = [result.Error ?? "That request was not acceptable."],
                });
            }

            return Unauthorized(result.Error ?? "Authentication failed.");
        }

        var user = result.User!;
        var access = result.AccessToken!;

        http.Response.Cookies.Append(RefreshCookie, result.RefreshToken!, new CookieOptions
        {
            HttpOnly = true,
            // Lax, not None. The dashboard and the API share a host in development and
            // differ only by port, which is same-site, so the cookie travels. A
            // deployment that puts them on different sites needs None plus Secure --
            // and None without Secure is rejected by browsers, which is why this is not
            // simply set to None here.
            SameSite = SameSiteMode.Lax,
            // Follows the request rather than being hardcoded: hardcoding true breaks
            // plain-http local development, hardcoding false ships an insecure cookie.
            Secure = http.Request.IsHttps,
            // Scoped to the endpoints that use it, so it is not attached to every API
            // call that has no business seeing it.
            Path = "/api/v1/auth",
            Expires = DateTimeOffset.UtcNow.AddDays(options.RefreshTokenDays),
        });

        return Results.Ok(new AuthResponse(
            access.Token,
            access.ExpiresAt,
            wantsBodyToken ? result.RefreshToken : null,
            new AuthenticatedUserResponse(
                user.UserId, user.Email, user.FullName,
                user.OrganizationId, user.OrganizationName, user.Role.ToString())));
    }

    private static IResult Unauthorized(string detail) =>
        Results.Problem(
            title: "Not signed in.",
            detail: detail,
            statusCode: StatusCodes.Status401Unauthorized);

    private static bool Invalid(object request, out IResult problem)
    {
        var results = new List<ValidationResult>();

        if (Validator.TryValidateObject(
                request, new ValidationContext(request), results, true))
        {
            problem = Results.Empty;
            return false;
        }

        problem = Results.ValidationProblem(results
            .GroupBy(r => r.MemberNames.FirstOrDefault() ?? "request")
            .ToDictionary(
                g => g.Key,
                g => g.Select(r => r.ErrorMessage ?? "Invalid value.").ToArray()));

        return true;
    }
}
