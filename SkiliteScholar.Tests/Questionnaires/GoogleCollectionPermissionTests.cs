using SkiliteScholar.Application.Questionnaires;

namespace SkiliteScholar.Tests.Questionnaires;

public sealed class GoogleCollectionPermissionTests
{
    [Fact]
    public void ExistingReadOnlySelectionDoesNotRequestWriteAccess()
    {
        var scopes = GoogleOAuthScopes.BuildScopeList(GoogleScopeSelection.FormsAndSheets);
        Assert.Contains(GoogleOAuthScopes.FormsBodyReadOnly, scopes);
        Assert.Contains(GoogleOAuthScopes.FormsResponsesReadOnly, scopes);
        Assert.Contains(GoogleOAuthScopes.SpreadsheetsReadOnly, scopes);
        Assert.DoesNotContain(GoogleOAuthScopes.DriveFile, scopes);
    }

    [Fact]
    public void AppFileWriteAccessRequiresExplicitSelectionAndDoesNotRequestWholeDrive()
    {
        var scopes = GoogleOAuthScopes.BuildScopeList(GoogleScopeSelection.AppCreatedFiles);
        Assert.Equal(new[] { GoogleOAuthScopes.OpenId, GoogleOAuthScopes.Email, GoogleOAuthScopes.DriveFile }, scopes);
        Assert.DoesNotContain("https://www.googleapis.com/auth/drive", scopes);
        Assert.DoesNotContain("https://www.googleapis.com/auth/spreadsheets", scopes);
    }

    [Theory]
    [InlineData(GoogleOAuthScopes.FormsBodyReadOnly)]
    [InlineData(GoogleOAuthScopes.FormsResponsesReadOnly)]
    [InlineData(GoogleOAuthScopes.SpreadsheetsReadOnly)]
    public void AppFilePermissionCoversDocumentedResourceReads(string scope)
        => Assert.True(GoogleOAuthScopes.Covers([GoogleOAuthScopes.DriveFile], scope));

    [Fact]
    public void ReadOnlyPermissionCannotAuthorizeWritesOrUnrelatedScopes()
    {
        Assert.False(GoogleOAuthScopes.Covers([GoogleOAuthScopes.FormsBodyReadOnly], GoogleOAuthScopes.DriveFile));
        Assert.False(GoogleOAuthScopes.Covers([GoogleOAuthScopes.DriveFile], "https://www.googleapis.com/auth/drive"));
        Assert.False(GoogleOAuthScopes.Covers([], GoogleOAuthScopes.FormsResponsesReadOnly));
    }
}
