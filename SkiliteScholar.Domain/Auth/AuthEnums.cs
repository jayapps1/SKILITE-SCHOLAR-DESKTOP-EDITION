namespace SkiliteScholar.Domain.Auth;

public enum AccountStatus
{
    Active = 0,
    Deleted = 1
}

public enum AcademicLevel
{
    Level100 = 100,
    Level200 = 200,
    Level300 = 300,
    Level400 = 400,
    Level500 = 500,
    Level600 = 600,
    Postgraduate = 700,
    Other = 999
}

public enum AuthenticationEventType
{
    RegistrationCompleted = 0,
    AuthenticatorEnrolled = 1,
    LoginSucceeded = 2,
    LoginFailed = 3,
    AccountLockedOut = 4,
    Logout = 5,
    ApplicationLocked = 6,
    ApplicationUnlocked = 7,
    AccountRecovered = 8,
    AuthenticatorReplaced = 9,
    RecoveryCodesRegenerated = 10,
    SessionRevoked = 11,
    PhoneNumberChanged = 12,
    AccountDeleted = 13,
    RecoveryFailed = 14
}
