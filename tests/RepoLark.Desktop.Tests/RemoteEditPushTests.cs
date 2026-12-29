using Avalonia.Headless.XUnit;
using RepoLark.Core;

namespace RepoLark.Desktop.Tests;

// What a change to a remote does to a review, or a push nobody knows the outcome of, that is about it.
public sealed class RemoteEditPushTests
{
    private static string Id(string start) => start.PadRight(40, 'a');

    private static GitRemote Remote(string name, string address) =>
        new(name, [RemoteAddress.Parse(address)], [RemoteAddress.Parse(address)]) { IsDefault = true };

    // Changes the remotes the reader gives next, as Git would.
    private sealed class Editor(WindowTests.Reader reader) : IRemoteEditor, IRemoteSetupReader
    {
        public Func<CancellationToken, Task> Before { get; set; } = _ => Task.CompletedTask;
        public Exception? Fails { get; set; }

        private static RemoteSetup Setup(GitRemote remote) => new(remote.Name, "f", remote)
            { Stored = remote.FetchUrls, Address = "https://example.com/a.git" };

        public Task<RemoteSetup?> RemoteSetupAsync(Repository repository, string name, CancellationToken token) =>
            Task.FromResult(reader.Remotes.Where(remote => remote.Name == name).Select(Setup).FirstOrDefault());

        private async Task<RemoteChanged> Put(GitRemote remote, CancellationToken token)
        {
            await Before(token);
            if (Fails == null) reader.Remotes = [remote];
            return Fails == null ? new(Setup(remote), null) : throw Fails;
        }

        public Task<RemoteChanged> AddRemoteAsync(Repository repository, string name, string address, CancellationToken token) =>
            Put(Remote(name, address), token);
        public Task<RemoteChanged> RenameRemoteAsync(Repository repository, RemoteSetup setup, string to, CancellationToken token) =>
            Put(setup.Remote with { Name = to }, token);
        public Task<RemoteChanged> ChangeAddressAsync(Repository repository, RemoteSetup setup, string address, bool push, CancellationToken token) =>
            Put(Remote(setup.Name, address), token);
        public async Task RemoveRemoteAsync(Repository repository, RemoteSetup setup, CancellationToken token)
        {
            await Put(setup.Remote, token);
            reader.Remotes = [];
        }
    }

    private static async Task<(MainWindow, WorkspaceView, RemoteWorkTests.Sync, Editor)> Open()
    {
        var origin = Remote("origin", "https://github.com/acme/orchard.git");
        WindowTests.Reader reader = null!;
        reader = new()
        {
            Files = [], Branch = new("feature/login", "No upstream", [], Id("0")), Remotes = [origin],
            Plan = (_, target) =>
            {
                var remote = reader.Remotes[0];
                return new("feature/login", Id("0"), reader.Remotes, remote, target ?? "feature/login", new(Id("0"), "") { Ahead = 1 })
                    { Tracking = $"refs/remotes/{remote.Name}/feature/login" };
            }
        };
        var sync = new RemoteWorkTests.Sync { Head = Id("0") };
        var window = new MainWindow(reader, new Store()) { RemoteSync = sync };
        window.Show();
        await window.OpenAsync(new("Projects/Orchard"));
        var workspace = window.ActiveView!.Workspace;
        var editor = new Editor(reader);
        (workspace.RemoteEditor, workspace.RemoteSetups) = (editor, editor);
        workspace.Nav.SelectedItem = workspace.RemotesNav;
        await RemoteEditTests.Press(window, workspace, workspace.Refresh, () => true);
        return (window, workspace, sync, editor);
    }

    private static async Task CutOffAsync(MainWindow window, WorkspaceView workspace, RemoteWorkTests.Sync sync)
    {
        sync.OnPush = (_, _) => throw new PushLostException("");
        await RemoteEditTests.Press(window, workspace, workspace.SyncButton, () => workspace.PushReview.Push.IsEffectivelyVisible);
        await RemoteEditTests.Press(window, workspace, workspace.PushReview.Push, () => workspace.PushReview.Check.IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task ACutOffPushIsCheckedAtTheRenamedRemote()
    {
        var (window, workspace, sync, _) = await Open();
        try
        {
            await CutOffAsync(window, workspace, sync);
            await RemoteEditTests.Choose(window, workspace, "origin", "Rename…");
            workspace.RemoteForm.NameBox.Text = "upstream";
            await RemoteEditTests.Press(window, workspace, workspace.RemoteForm.Accept, () => !workspace.RemoteForm.IsVisible);
            Assert.False(workspace.Problem.IsVisible);
            // The review never says whether the push arrived by itself.
            sync.OnCheck = () => [new("github.com/acme/orchard", Id("0"), true)];
            await RemoteEditTests.Press(window, workspace, workspace.SyncButton, () => sync.Checks.Count > 0);
            Assert.Equal("upstream", sync.Checks[0].Remote);
            Assert.Single(sync.Requests);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(true, "origin was removed.")]
    [InlineData(false, "origin has another address.")]
    public async Task ACutOffPushThatCanNoLongerBeCheckedIsForgottenOutLoud(bool remove, string reason)
    {
        var (window, workspace, sync, _) = await Open();
        try
        {
            await CutOffAsync(window, workspace, sync);
            await RemoteEditTests.Choose(window, workspace, "origin", remove ? "Remove…" : "Change address…");
            var form = workspace.RemoteForm;
            Assert.Contains("The last push of feature/login to origin was cut off.", form.Warning.Text);
            if (!remove) form.AddressBox.Text = "https://example.com/other.git";
            await RemoteEditTests.Press(window, workspace, form.Accept, () => !form.IsVisible);
            Assert.EndsWith(reason, workspace.Problem.Text);
            Assert.False(workspace.PushReview.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AReviewOfARemoteThatWasRenamedElsewhereCloses()
    {
        var (window, workspace, _, editor) = await Open();
        try
        {
            await RemoteEditTests.Press(window, workspace, workspace.SyncButton, () => workspace.PushReview.Push.IsEffectivelyVisible);
            var setup = (await editor.RemoteSetupAsync(null!, "origin", default))!;
            await editor.RenameRemoteAsync(null!, setup, "upstream", default);
            await RemoteEditTests.Press(window, workspace, workspace.Refresh, () => !workspace.PushReview.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CancelingSaysNothingChangedAndKeepsTheForm()
    {
        var (window, workspace, _, editor) = await Open();
        try
        {
            editor.Before = token => Task.Delay(Timeout.Infinite, token);
            await RemoteEditTests.Choose(window, workspace, "origin", "Rename…");
            workspace.RemoteForm.NameBox.Text = "upstream";
            workspace.RemoteForm.Accept.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            await RemoteEditTests.Until(() => workspace.IsBusy);
            workspace.Cancel();
            await RemoteEditTests.Until(() => !workspace.IsBusy);
            Assert.Equal("Canceled. Nothing was changed.", window.StatusBar.Message.Text);
            Assert.Equal("origin", Assert.Single(RemoteEditTests.Rows(workspace)).Name);
            Assert.True(workspace.RemoteForm.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AFailurePartWaySaysHowFarItGotAndCannotBeRepeatedUnseen()
    {
        var (window, workspace, _, editor) = await Open();
        try
        {
            editor.Fails = new RemotePartlyException("origin is still there. No longer following it: main.", "error: could not lock");
            await RemoteEditTests.Choose(window, workspace, "origin", "Remove…");
            var form = workspace.RemoteForm;
            await RemoteEditTests.Press(window, workspace, form.Accept, () => form.Problem.IsVisible);
            Assert.Equal(("origin is still there. No longer following it: main.", "error: could not lock"), (form.Problem.Text, form.Problem.Detail));
            Assert.False(form.Accept.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }
}
