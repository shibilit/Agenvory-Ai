using Agenvory.Application.Interfaces;
using Agenvory.Domain.Entities;
using Microsoft.AspNetCore.Identity;

namespace Agenvory.Infrastructure.Identity;

/// <summary>
/// Password hashing, delegated to ASP.NET Core Identity's <see cref="PasswordHasher{T}"/>.
/// </summary>
/// <remarks>
/// <para>
/// Not hand-rolled, and not a bare SHA. This is PBKDF2-HMAC-SHA512 with a per-password
/// salt and a current iteration count, in a versioned format that records the parameters
/// alongside the hash — which is what makes raising the work factor later possible at
/// all. Writing any of that here would be re-deriving a reviewed implementation that
/// ships with the framework, and getting one detail wrong is not recoverable once
/// production hashes exist.
/// </para>
/// <para>
/// Only the hasher is used, not the rest of Identity: this project has its own users,
/// organizations and token flow, and adopting the full stack would mean its schema and
/// its opinions about tenancy too.
/// </para>
/// </remarks>
public sealed class IdentityPasswordHasher : IPasswordHasher
{
    private readonly PasswordHasher<User> _hasher = new();

    /// <summary>
    /// A stand-in user. The framework's hasher takes one so an implementation *can*
    /// mix in user data; this one does not, so the instance is irrelevant and a shared
    /// empty object avoids pretending otherwise.
    /// </summary>
    private static readonly User Subject = new();

    public string Hash(string password)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);

        return _hasher.HashPassword(Subject, password);
    }

    public PasswordVerification Verify(string hash, string password)
    {
        if (string.IsNullOrEmpty(hash) || string.IsNullOrEmpty(password))
        {
            return PasswordVerification.Failed;
        }

        // A malformed stored hash throws rather than returning Failed. That is a
        // corrupt row, not a wrong password, and letting it surface as "wrong password"
        // would send someone resetting a credential that was never the problem.
        PasswordVerificationResult result;

        try
        {
            result = _hasher.VerifyHashedPassword(Subject, hash, password);
        }
        catch (FormatException)
        {
            return PasswordVerification.Failed;
        }

        return result switch
        {
            PasswordVerificationResult.Success => PasswordVerification.Succeeded,
            PasswordVerificationResult.SuccessRehashNeeded => PasswordVerification.NeedsRehash,
            _ => PasswordVerification.Failed,
        };
    }
}
