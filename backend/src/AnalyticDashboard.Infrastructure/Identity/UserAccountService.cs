using AnalyticDashboard.Application.Auth.Accounts;
using Microsoft.AspNetCore.Identity;
using AnalyticDashboard.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AnalyticDashboard.Infrastructure.Identity;

public sealed class UserAccountService : IUserAccountService
{
    private const int MaxLookupInputLength = 256;

    private readonly UserManager<ApplicationUser> _userManager;
    private readonly SignInManager<ApplicationUser> _signInManager;
    private readonly AppDbContext _dbContext;

    public UserAccountService(
        UserManager<ApplicationUser> userManager,
        SignInManager<ApplicationUser> signInManager,
        AppDbContext dbContext)
    {
        _userManager = userManager;
        _signInManager = signInManager;
        _dbContext = dbContext;
    }

    private string? ValidateEmailInput(string? email)
    {
        if (string.IsNullOrEmpty(email) || email.Contains('\0'))
        {
            return "A valid email is required.";
        }

        var limit = _dbContext.Model.FindEntityType(typeof(ApplicationUser))!
            .FindProperty(nameof(ApplicationUser.Email))!.GetMaxLength();
        if (limit is { } max && email.Length > max && email.EnumerateRunes().Take(max + 1).Count() > max)
        {
            return $"Email cannot be longer than {max} characters.";
        }

        // Identity 10.0.16 bounds Unicode normalization by UTF-16 length.
        // PostgreSQL column limits above count Unicode scalars instead.
        return email.Length > MaxLookupInputLength ? "A valid email is required." : null;
    }

    private Task<ApplicationUser?> FindByEmailAsync(string email) =>
        ValidateEmailInput(email) is null
            ? _userManager.FindByEmailAsync(email)
            : Task.FromResult<ApplicationUser?>(null);

    public async Task<UserAccountCreationResult> CreateAsync(
        string email,
        string displayName,
        string password)
    {
        if (ValidateEmailInput(email) is { } errorMessage)
        {
            return new UserAccountCreationResult.InvalidEmail(errorMessage);
        }

        var userType = _dbContext.Model.FindEntityType(typeof(ApplicationUser))!;
        (string Property, string? Value)[] accountNames =
        [
            (nameof(ApplicationUser.UserName), email),
            (nameof(ApplicationUser.NormalizedEmail), _userManager.NormalizeEmail(email)),
            (nameof(ApplicationUser.NormalizedUserName), _userManager.NormalizeName(email))
        ];

        foreach (var (property, value) in accountNames)
        {
            var maxLength = userType.FindProperty(property)!.GetMaxLength();
            if (maxLength is { } limit && value?.EnumerateRunes().Count() > limit)
            {
                return new UserAccountCreationResult.InvalidEmail(
                    $"Email cannot be longer than {limit} characters."
                );
            }
        }

        var user = new ApplicationUser
        {
            Email = email,
            UserName = email,
            DisplayName = displayName
        };

        IdentityResult result;

        try
        {
            result = await _userManager.CreateAsync(
                user,
                password
            );
        }
        catch (DbUpdateException exception)
            when (exception is
                  {
                      InnerException: PostgresException
                      {
                          SqlState: PostgresErrorCodes.UniqueViolation,
                          ConstraintName: ApplicationUserDatabaseNames.EmailUniqueIndex
                          or ApplicationUserDatabaseNames.UserNameUniqueIndex
                      }
                  })
        {
            _dbContext.Entry(user).State = EntityState.Detached;

            return new UserAccountCreationResult.EmailAlreadyExists(
                email
            );
        }

        if (result.Succeeded)
        {
            return new UserAccountCreationResult.Success(
                user.Id,
                user.CreatedAtUtc
            );
        }

        var errors = result.Errors.ToList();

        if (errors.Any(error =>
                error.Code is "DuplicateEmail" or "DuplicateUserName"))
        {
            return new UserAccountCreationResult.EmailAlreadyExists(
                email
            );
        }

        if (errors.Any(error =>
                error.Code is "InvalidEmail" or "InvalidUserName"))
        {
            var error = errors.First(error =>
                error.Code is "InvalidEmail" or "InvalidUserName"
            );

            return new UserAccountCreationResult.InvalidEmail(
                error.Description
            );
        }

        var passwordErrors = errors
            .Where(error =>
                error.Code.StartsWith(
                    "Password",
                    StringComparison.Ordinal
                )
            )
            .Select(error => error.Description)
            .ToList();

        if (passwordErrors.Count > 0)
        {
            return new UserAccountCreationResult.InvalidPassword(
                passwordErrors
            );
        }

        throw new InvalidOperationException(
            $"Unexpected Identity error(s): {string.Join(
                ", ",
                errors.Select(error =>
                    $"{error.Code}: {error.Description}"
                )
            )}"
        );
    }

    public async Task<UserEmailConfirmationStatusResult> GetEmailConfirmationStatusAsync(
        Guid userId)
    {
        var user = await _userManager.FindByIdAsync(
            userId.ToString()
        );

        if (user == null)
        {
            return new UserEmailConfirmationStatusResult.UserNotFound();
        }

        return user.EmailConfirmed
            ? new UserEmailConfirmationStatusResult.Confirmed()
            : new UserEmailConfirmationStatusResult.NotConfirmed();
    }

    public async Task<UserSignInResult> SignInAsync(
        Guid userId)
    {
        var user = await _userManager.FindByIdAsync(
            userId.ToString()
        );

        if (user == null)
        {
            return new UserSignInResult.UserNotFound();
        }

        if (!user.EmailConfirmed)
        {
            return new UserSignInResult.EmailNotConfirmed();
        }

        await _signInManager.SignInAsync(
            user,
            isPersistent: false
        );

        return new UserSignInResult.Success();
    }

    public async Task<UserPasswordSignInResult> SignInWithPasswordAsync(
        string email,
        string password,
        bool rememberMe)
    {
        var user = await FindByEmailAsync(email);

        if (user == null)
        {
            return new UserPasswordSignInResult.InvalidCredentials();
        }

        var result = await _signInManager.PasswordSignInAsync(
            user,
            password,
            isPersistent: rememberMe,
            lockoutOnFailure: true
        );

        if (result.Succeeded)
        {
            return new UserPasswordSignInResult.Success();
        }

        // Identity checks confirmation before lockout and password verification.
        // Protect the legacy 409 response without allowing an unconfirmed sign-in.
        if (result.IsNotAllowed && !user.EmailConfirmed)
        {
            if (_userManager.SupportsUserLockout
                && await _userManager.IsLockedOutAsync(user))
            {
                return new UserPasswordSignInResult.InvalidCredentials();
            }

            if (await _userManager.CheckPasswordAsync(user, password))
            {
                return new UserPasswordSignInResult.EmailNotConfirmed();
            }

            if (_userManager.SupportsUserLockout)
            {
                await _userManager.AccessFailedAsync(user);
            }
        }

        return new UserPasswordSignInResult.InvalidCredentials();
    }

    public async Task<UserAccountDetailsResult> GetByIdAsync(
        Guid userId)
    {
        var user = await _userManager.FindByIdAsync(
            userId.ToString()
        );

        if (user == null)
        {
            return new UserAccountDetailsResult.UserNotFound();
        }

        return new UserAccountDetailsResult.Success(
            user.Id,
            user.Email ?? throw new InvalidOperationException(
                $"User '{user.Id}' does not have an email address."
            ),
            user.DisplayName,
            user.CreatedAtUtc
        );
    }

    public async Task<UserEmailConfirmationLookupResult> FindForConfirmationAsync(
        string email)
    {
        var user = await FindByEmailAsync(email);

        if (user == null)
        {
            return new UserEmailConfirmationLookupResult.UserNotFound();
        }

        if (user.EmailConfirmed)
        {
            return new UserEmailConfirmationLookupResult.AlreadyConfirmed();
        }

        return new UserEmailConfirmationLookupResult.Unconfirmed(
            user.Id,
            user.Email ?? throw new InvalidOperationException(
                $"User '{user.Id}' does not have an email address."
            )
        );
    }

    public async Task<UserPasswordResetLookupResult> FindForPasswordResetAsync(
        string email)
    {
        var user = await FindByEmailAsync(email);

        if (user == null)
        {
            return new UserPasswordResetLookupResult.UserNotFound();
        }

        return new UserPasswordResetLookupResult.Found(
            user.Id,
            user.Email ?? throw new InvalidOperationException(
                $"User '{user.Id}' does not have an email address."
            )
        );
    }

    public async Task SignOutAsync()
    {
        await _signInManager.SignOutAsync();
    }
}
