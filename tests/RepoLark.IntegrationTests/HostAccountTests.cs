using System.Text.Json.Nodes;
using RepoLark.Core;
using RepoLark.Infrastructure;

namespace RepoLark.IntegrationTests;

public sealed class HostAccountTests
{
    [Fact]
    public async Task TheAccountIsSavedWithoutItsTokenAndNeverExported()
    {
        var folder = Directory.CreateTempSubdirectory("repolark-accounts-");
        try
        {
            var file = Path.Combine(folder.FullName, "settings.json");
            var settings = new AppSettings { Accounts = new([new(HostType.GitHub, "github.com", "octocat")]) };
            await new JsonSettingsStore(file).SaveAsync(settings);
            Assert.Equal(settings.Accounts, new JsonSettingsStore(file).Load().Accounts);
            Assert.Equal(["Type", "Host", "Login"], JsonNode.Parse(File.ReadAllText(file))!["Accounts"]![0]!.AsObject().Select(pair => pair.Key));

            var copy = Path.Combine(folder.FullName, "export.json");
            await JsonSettingsStore.ExportAsync(copy, settings);
            Assert.DoesNotContain("octocat", File.ReadAllText(copy));
            Assert.Equal(settings.Accounts, (await JsonSettingsStore.ImportAsync(copy, settings)).Accounts);

            File.WriteAllText(file, """{"Accounts":[1,{"Host":"github.com"},{"Type":"GitHub","Host":"a/b","Login":"x"},{"Type":"Nope","Host":"github.com","Login":"x"}]}""");
            Assert.Empty(new JsonSettingsStore(file).Load().Accounts);
        }
        finally { folder.Delete(recursive: true); }
    }

    // Runs where the session has a vault of its own to try, as this one would write to the user's.
    [Fact]
    public async Task TheVaultKeepsAndForgetsAToken()
    {
        if (Environment.GetEnvironmentVariable("REPOLARK_TEST_VAULT") != "1") Assert.Skip("Set REPOLARK_TEST_VAULT=1 to use the vault of this session.");
        var vault = TokenVault.System();
        var account = new HostAccount(HostType.GitHub, "vault-test.example", "octocat");
        await vault.DeleteAsync(account);
        Assert.Null(await vault.ReadAsync(account));
        foreach (var secret in new[] { "first-token", "second-token" })
        {
            await vault.SaveAsync(account, HostToken.Parse(secret)!);
            Assert.Equal(secret, (await vault.ReadAsync(account))!.Reveal());
        }
        Assert.Null(await vault.ReadAsync(account with { Login = "other" }));
        await vault.DeleteAsync(account);
        Assert.Null(await vault.ReadAsync(account));
    }

    [Fact]
    public async Task WithoutAVaultItSaysSo()
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS") != null) Assert.Skip("There can be a vault here.");
        var failure = await Assert.ThrowsAsync<VaultException>(() =>
            TokenVault.System().SaveAsync(new(HostType.GitHub, "vault-test.example", "octocat"), HostToken.Parse("hidden-token")!));
        Assert.DoesNotContain("hidden-token", failure.ToString());
    }
}
