// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Microsoft.Identity.Client;
using Moq;
using XboxDevCLI.Services;
using Xunit;

namespace XboxDevCLI.UnitTest;

// Replaces the token cache registration that every test shares.
[Collection(nameof(CliStateEnvironmentCollection))]
public sealed class AuthenticationServiceCacheTests : IDisposable
{
    private readonly string _stateDirectory = Path.Combine(Path.GetTempPath(), $"xbox-cache-tests-{Guid.NewGuid():N}");

    public void Dispose()
    {
        TestEnvironment.Reset();
        if (Directory.Exists(_stateDirectory))
        {
            Directory.Delete(_stateDirectory, recursive: true);
        }
    }

    /// <summary>
    /// Without a keyring backend set, MSAL's cache helper throws on Linux and macOS, so every
    /// signed-in command would fail. The Linux keyring and the macOS Keychain ignore the state
    /// folder, so this runs only where it can't touch a developer's own: on Windows, whose cache
    /// is a file in the state folder, and on Linux in GitHub Actions.
    /// </summary>
    [Fact]
    public async Task RegisterPersistedTokenCacheAsync_ConnectsAWorkingCache()
    {
        var onCiLinux = OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true";
        if (!OperatingSystem.IsWindows() && !onCiLinux)
        {
            return;
        }

        CliState.Locate = () => _stateDirectory;
        var app = PublicClientApplicationBuilder.Create(Guid.NewGuid().ToString()).Build();

        await AuthenticationService.RegisterPersistedTokenCacheAsync(app.UserTokenCache);

        Assert.Empty(await app.GetAccountsAsync());
    }

    [Fact]
    public async Task GetCachedAccountAsync_RegistersTheTokenCacheOnce_ThroughTheReplaceableRegistration()
    {
        var tokenCache = Mock.Of<ITokenCache>();
        var app = new Mock<IPublicClientApplication>();
        app.SetupGet(application => application.UserTokenCache).Returns(tokenCache);
        app.Setup(application => application.GetAccountsAsync()).ReturnsAsync([]);
        var registered = new List<ITokenCache>();
        AuthenticationService.RegisterTokenCacheAsync = cache =>
        {
            registered.Add(cache);
            return Task.CompletedTask;
        };
        var auth = new AuthenticationService(TestSettings.SignIn(), app.Object);

        await auth.GetCachedAccountAsync(CancellationToken.None);
        await auth.GetCachedAccountAsync(CancellationToken.None);

        Assert.Same(tokenCache, Assert.Single(registered));
    }
}
