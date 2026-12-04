// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Microsoft.Identity.Client;
using Moq;
using XboxDevCLI.Services;
using Xunit;

namespace XboxDevCLI.UnitTest;

/// <summary>
/// Commands send requests in parallel, and each looks up the signed-in account for its token. MSAL
/// empties its in-memory cache to reload it before every call, so a lookup that overlaps another
/// call finds no account.
/// </summary>
// Registering the real token cache warns on stderr when Linux has no keyring.
[Collection("ConsoleRedirect")]
public class AuthenticationServiceConcurrencyTests
{
    [Fact]
    public async Task GetCachedAccountAsync_FromParallelRequests_FindsTheAccountEveryTime()
    {
        var account = Mock.Of<IAccount>(cached =>
            cached.Username == "dev@nodpublishers.com"
            && cached.HomeAccountId == new AccountId("dev.tenant", "dev", "tenant"));
        int lookups = 0;
        var app = new Mock<IPublicClientApplication>();
        app.SetupGet(application => application.UserTokenCache).Returns(Mock.Of<ITokenCache>());
        app.Setup(application => application.GetAccountsAsync()).Returns(async () =>
        {
            bool overlapped = Interlocked.Increment(ref lookups) > 1;
            await Task.Delay(50);
            overlapped |= Volatile.Read(ref lookups) > 1;
            Interlocked.Decrement(ref lookups);
            return overlapped ? [] : [account];
        });
        var auth = new AuthenticationService(TestSettings.SignIn(), app.Object);

        IAccount?[] found = await Task.WhenAll(Enumerable.Range(0, 4)
            .Select(_ => Task.Run(() => auth.GetCachedAccountAsync(CancellationToken.None))));

        Assert.All(found, result => Assert.Same(account, result));
    }
}
