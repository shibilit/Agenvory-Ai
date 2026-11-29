using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Agenvory.Domain.Enums;

namespace Agenvory.IntegrationTests.Api;

/// <summary>
/// Signing in, refreshing, signing out, and what happens without a token.
/// </summary>
/// <remarks>
/// The storage is in-memory; everything that decides whether a caller gets in is real —
/// PBKDF2 verification, JWT signing, the bearer middleware and the fallback
/// authorization policy.
/// </remarks>
public class AuthEndpointTests : IClassFixture<AgenvoryApiFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly AgenvoryApiFactory _factory;

    public AuthEndpointTests(AgenvoryApiFactory factory)
    {
        _factory = factory;
        _factory.ResetDoubles();
    }

    /// <summary>
    /// Asks for the refresh token in the body. A browser gets an httpOnly cookie; a
    /// test has no cookie jar worth the trouble.
    /// </summary>
    private static void WantsBodyToken(HttpClient client) =>
        client.DefaultRequestHeaders.Add("X-Agenvory-Token-In-Body", "true");

    private async Task<JsonElement> LoginAsync(
        HttpClient client,
        string? email = null,
        string? password = null,
        Guid? organizationId = null)
    {
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            email = email ?? AgenvoryApiFactory.TestEmail,
            password = password ?? AgenvoryApiFactory.TestPassword,
            organizationId,
        });

        response.EnsureSuccessStatusCode();

        return await response.Content.ReadFromJsonAsync<JsonElement>(Json);
    }

    // ---- the closed door -----------------------------------------------------------

    [Theory]
    [InlineData("/api/v1/runs")]
    [InlineData("/api/v1/agents")]
    [InlineData("/api/v1/tools")]
    [InlineData("/api/v1/mcp")]
    [InlineData("/api/v1/memories")]
    [InlineData("/api/v1/usage")]
    public async Task EveryDataEndpoint_RefusesAnAnonymousCaller(string path)
    {
        var client = _factory.CreateAnonymousClient();

        var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("/health")]
    [InlineData("/api/v1/ping")]
    public async Task TheProbes_StayAnonymous(string path)
    {
        // Something has to be reachable without a credential, or a load balancer cannot
        // tell whether the process is alive.
        var client = _factory.CreateAnonymousClient();

        var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task AGarbageToken_IsRefused()
    {
        var client = _factory.CreateAnonymousClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", "not.a.jwt");

        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await client.GetAsync("/api/v1/agents")).StatusCode);
    }

    [Fact]
    public async Task ATokenSignedWithTheWrongKey_IsRefused()
    {
        // The signature check is the whole of the security model here: without it,
        // anyone could mint a token naming any organization.
        var forged = ForgeToken("someone-elses-signing-key-that-is-long-enough-1234");

        var client = _factory.CreateAnonymousClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", forged);

        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await client.GetAsync("/api/v1/agents")).StatusCode);
    }

    private static string ForgeToken(string signingKey)
    {
        var issuer = new Agenvory.Infrastructure.Identity.JwtAccessTokenIssuer(
            Microsoft.Extensions.Options.Options.Create(
                new Agenvory.Application.Auth.AuthOptions
                {
                    SigningKey = signingKey,
                    Issuer = "agenvory-tests",
                    Audience = "agenvory-tests",
                }));

        return issuer.Issue(new Agenvory.Application.Interfaces.AuthenticatedUser(
            Guid.NewGuid(), "attacker@example.test", null,
            Guid.NewGuid(), "Someone else", OrganizationRole.Owner)).Token;
    }

    // ---- signing in ----------------------------------------------------------------

    [Fact]
    public async Task Login_ReturnsAnAccessTokenThatWorks()
    {
        var client = _factory.CreateAnonymousClient();

        var body = await LoginAsync(client);
        var token = body.GetProperty("accessToken").GetString();

        Assert.False(string.IsNullOrWhiteSpace(token));
        Assert.Equal(
            AgenvoryApiFactory.TestEmail,
            body.GetProperty("user").GetProperty("email").GetString());
        Assert.Equal(
            AgenvoryApiFactory.TestOrganizationId,
            body.GetProperty("user").GetProperty("organizationId").GetGuid());

        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", token);

        Assert.Equal(
            HttpStatusCode.OK, (await client.GetAsync("/api/v1/agents")).StatusCode);
    }

    [Fact]
    public async Task Login_WithTheWrongPassword_IsRefused()
    {
        var client = _factory.CreateAnonymousClient();

        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            email = AgenvoryApiFactory.TestEmail,
            password = "not the password",
        });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Login_ForAnUnknownAccount_SaysTheSameThingAsAWrongPassword()
    {
        var client = _factory.CreateAnonymousClient();

        var unknown = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            email = "nobody@example.test",
            password = "whatever",
        });

        var wrong = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            email = AgenvoryApiFactory.TestEmail,
            password = "not the password",
        });

        // Identical answers, so the endpoint cannot be used to find out which addresses
        // have accounts. Compared field by field rather than as whole bodies, because
        // ProblemDetails carries a per-request traceId that always differs.
        Assert.Equal(unknown.StatusCode, wrong.StatusCode);

        var unknownBody = await unknown.Content.ReadFromJsonAsync<JsonElement>(Json);
        var wrongBody = await wrong.Content.ReadFromJsonAsync<JsonElement>(Json);

        Assert.Equal(
            unknownBody.GetProperty("title").GetString(),
            wrongBody.GetProperty("title").GetString());
        Assert.Equal(
            unknownBody.GetProperty("detail").GetString(),
            wrongBody.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Login_DoesNotReturnTheRefreshTokenInTheBodyByDefault()
    {
        var client = _factory.CreateAnonymousClient();

        var body = await LoginAsync(client);

        // A browser gets it as an httpOnly cookie, where script cannot read it. Putting
        // it in the body as well would hand a cross-site scripting bug the long-lived
        // credential the cookie exists to protect.
        Assert.Equal(JsonValueKind.Null, body.GetProperty("refreshToken").ValueKind);
    }

    [Fact]
    public async Task Login_SetsAnHttpOnlyRefreshCookie()
    {
        var client = _factory.CreateAnonymousClient();

        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            email = AgenvoryApiFactory.TestEmail,
            password = AgenvoryApiFactory.TestPassword,
        });

        var cookie = Assert.Single(
            response.Headers.GetValues("Set-Cookie"),
            value => value.StartsWith("agenvory_refresh=", StringComparison.Ordinal));

        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        // Scoped to the auth endpoints, so it is not attached to every other API call.
        Assert.Contains("path=/api/v1/auth", cookie, StringComparison.OrdinalIgnoreCase);
    }

    // ---- multiple organizations ----------------------------------------------------

    [Fact]
    public async Task Login_WithSeveralOrganizationsAndNoChoice_AsksWhichOne()
    {
        var multi = _factory.Users.Seed(
            "multi@example.test", "another password entirely",
            Guid.NewGuid(), "First org");

        _factory.Users.AddMembership(multi.UserId, Guid.NewGuid(), "Second org");

        var client = _factory.CreateAnonymousClient();

        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            email = "multi@example.test",
            password = "another password entirely",
        });

        // Not a 401: the credentials were right. The caller has to say which
        // organization they want, and the answer tells them the options.
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Json);
        var organizations = problem.GetProperty("organizations").EnumerateArray().ToList();

        Assert.Equal(2, organizations.Count);
    }

    [Fact]
    public async Task Login_ForAnOrganizationTheUserIsNotIn_IsRefused()
    {
        var client = _factory.CreateAnonymousClient();

        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            email = AgenvoryApiFactory.TestEmail,
            password = AgenvoryApiFactory.TestPassword,
            organizationId = Guid.NewGuid(),
        });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // ---- refreshing ----------------------------------------------------------------

    [Fact]
    public async Task Refresh_RotatesTheTokenAndRevokesTheOldOne()
    {
        var client = _factory.CreateAnonymousClient();
        WantsBodyToken(client);

        var first = await LoginAsync(client);
        var firstRefresh = first.GetProperty("refreshToken").GetString();

        var response = await client.PostAsJsonAsync("/api/v1/auth/refresh", new
        {
            refreshToken = firstRefresh,
        });

        response.EnsureSuccessStatusCode();

        var second = await response.Content.ReadFromJsonAsync<JsonElement>(Json);
        var secondRefresh = second.GetProperty("refreshToken").GetString();

        Assert.NotEqual(firstRefresh, secondRefresh);
        Assert.False(string.IsNullOrWhiteSpace(second.GetProperty("accessToken").GetString()));

        // The old one is spent. Rotation is only worth anything if the previous token
        // stops working the moment it is exchanged.
        var replay = await client.PostAsJsonAsync("/api/v1/auth/refresh", new
        {
            refreshToken = firstRefresh,
        });

        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
    }

    [Fact]
    public async Task Refresh_WithAReusedToken_KillsTheWholeSession()
    {
        var client = _factory.CreateAnonymousClient();
        WantsBodyToken(client);

        var first = await LoginAsync(client);
        var firstRefresh = first.GetProperty("refreshToken").GetString();

        var rotated = await client.PostAsJsonAsync("/api/v1/auth/refresh", new
        {
            refreshToken = firstRefresh,
        });

        var current = (await rotated.Content.ReadFromJsonAsync<JsonElement>(Json))
            .GetProperty("refreshToken").GetString();

        // Replaying the spent token says someone has a copy of it. There is no way to
        // tell which holder is the attacker, so the whole chain goes -- including the
        // token the legitimate client is holding right now.
        await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = firstRefresh });

        var afterReuse = await client.PostAsJsonAsync("/api/v1/auth/refresh", new
        {
            refreshToken = current,
        });

        Assert.Equal(HttpStatusCode.Unauthorized, afterReuse.StatusCode);
    }

    [Fact]
    public async Task Refresh_AfterMembershipIsRevoked_Fails()
    {
        var client = _factory.CreateAnonymousClient();
        WantsBodyToken(client);

        var login = await LoginAsync(client);
        var refresh = login.GetProperty("refreshToken").GetString();

        _factory.Users.RemoveMembership(
            _factory.SeededUser.UserId, AgenvoryApiFactory.TestOrganizationId);

        // Membership is re-read on every refresh rather than trusted from the token, so
        // removing someone takes effect within one access token's lifetime instead of
        // within a fortnight.
        var response = await client.PostAsJsonAsync("/api/v1/auth/refresh", new
        {
            refreshToken = refresh,
        });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Refresh_WithNoToken_IsRefusedRatherThanCrashing()
    {
        var client = _factory.CreateAnonymousClient();

        var response = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // ---- signing out ---------------------------------------------------------------

    [Fact]
    public async Task Logout_EndsTheSession()
    {
        var client = _factory.CreateAnonymousClient();
        WantsBodyToken(client);

        var login = await LoginAsync(client);
        var refresh = login.GetProperty("refreshToken").GetString();

        var logout = await client.PostAsJsonAsync("/api/v1/auth/logout", new
        {
            refreshToken = refresh,
        });

        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);

        var afterwards = await client.PostAsJsonAsync("/api/v1/auth/refresh", new
        {
            refreshToken = refresh,
        });

        Assert.Equal(HttpStatusCode.Unauthorized, afterwards.StatusCode);
    }

    [Fact]
    public async Task Logout_WithAnUnknownToken_StillReportsSuccess()
    {
        var client = _factory.CreateAnonymousClient();

        var response = await client.PostAsJsonAsync("/api/v1/auth/logout", new
        {
            refreshToken = "a token that was never issued",
        });

        // Signing out is not a place to tell a caller whether they held a valid
        // credential, and there is nothing they would do differently either way.
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    // ---- who am I ------------------------------------------------------------------

    [Fact]
    public async Task Me_DescribesTheSignedInUserAndTheirOrganization()
    {
        var client = _factory.CreateClient();

        var me = await client.GetFromJsonAsync<JsonElement>("/api/v1/auth/me", Json);

        Assert.Equal(_factory.SeededUser.UserId, me.GetProperty("userId").GetGuid());
        Assert.Equal(AgenvoryApiFactory.TestEmail, me.GetProperty("email").GetString());
        Assert.Equal(
            AgenvoryApiFactory.TestOrganizationId,
            me.GetProperty("organizationId").GetGuid());
        Assert.Equal("Owner", me.GetProperty("role").GetString());
    }

    [Fact]
    public async Task Me_RefusesAnAnonymousCaller()
    {
        var client = _factory.CreateAnonymousClient();

        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await client.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Organizations_ListsWhatTheUserBelongsTo()
    {
        var client = _factory.CreateClient();

        var organizations = await client.GetFromJsonAsync<JsonElement>(
            "/api/v1/auth/organizations", Json);

        var only = Assert.Single(organizations.EnumerateArray());

        Assert.Equal(
            AgenvoryApiFactory.TestOrganizationId,
            only.GetProperty("organizationId").GetGuid());
    }

    // ---- registering ---------------------------------------------------------------

    [Fact]
    public async Task Register_CreatesAnAccountAnOrganizationAndASession()
    {
        var client = _factory.CreateAnonymousClient();

        var response = await client.PostAsJsonAsync("/api/v1/auth/register", new
        {
            email = "founder@example.test",
            password = "a sufficiently long password",
            fullName = "A Founder",
            organizationName = "Newly Founded Ltd",
        });

        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Json);
        var user = body.GetProperty("user");

        Assert.Equal("founder@example.test", user.GetProperty("email").GetString());
        Assert.Equal("Newly Founded Ltd", user.GetProperty("organizationName").GetString());
        // Whoever creates the organization owns it; there is nobody else to be owner.
        Assert.Equal("Owner", user.GetProperty("role").GetString());
    }

    [Fact]
    public async Task Register_RefusesAShortPassword()
    {
        var client = _factory.CreateAnonymousClient();

        var response = await client.PostAsJsonAsync("/api/v1/auth/register", new
        {
            email = "short@example.test",
            password = "short",
            organizationName = "Anything",
        });

        // 400, not 401: the credentials were never the problem, the request was.
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Register_RefusesAnAddressThatAlreadyHasAnAccount()
    {
        var client = _factory.CreateAnonymousClient();

        var response = await client.PostAsJsonAsync("/api/v1/auth/register", new
        {
            email = AgenvoryApiFactory.TestEmail,
            password = "a sufficiently long password",
            organizationName = "Duplicate Ltd",
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Register_RequiresAnOrganizationName()
    {
        var client = _factory.CreateAnonymousClient();

        var response = await client.PostAsJsonAsync("/api/v1/auth/register", new
        {
            email = "nameless@example.test",
            password = "a sufficiently long password",
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
