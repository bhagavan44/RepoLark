using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using RepoLark.Core;
using Xunit;
using Reader = RepoLark.Desktop.Tests.WindowTests.Reader;

namespace RepoLark.Desktop.Tests;

public class SettingsTests
{
    private static string Folder(string name) => Path.Combine(Path.GetTempPath(), "RepoLark-tests", name);

    private static Store Trusted(params string[] names) => new()
    {
        State = new()
        {
            Repositories = [.. names.Select(name => new SavedRepository(Folder(name), false, default))],
            OpenTabs = [.. names.Select(Folder)]
        }
    };

    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        button.Command?.Execute(button.CommandParameter);
    }

    private static T Named<T>(Visual root, string name) where T : Control => root.GetVisualDescendants().OfType<T>()
        .Single(control => Avalonia.Automation.AutomationProperties.GetName(control) == name && control.IsEffectivelyVisible);

    private static SettingsViewModel Open(MainWindow window, string section)
    {
        Click(window.TitleBar.SettingsButton);
        var model = (SettingsViewModel)window.Settings.DataContext!;
        model.Section = model.Sections.Single(s => s.Name == section);
        window.UpdateLayout();
        return model;
    }

    [AvaloniaFact]
    public void OpensFromTheButtonAndTheKeyboardAndCloses()
    {
        var store = Trusted("Orchard");
        var window = new MainWindow(new Reader(), store);
        window.Show();
        try
        {
            window.Shell.ActiveTab = window.Shell.Home;
            Click(window.TitleBar.SettingsButton);
            Assert.True(window.Settings.IsVisible);
            Assert.False(window.Home.IsVisible);
            Assert.Equal("Changes are saved as you make them", window.StatusBar.Message.Text);
            Click(window.TitleBar.SettingsButton);
            Assert.Single(window.Shell.Tabs.OfType<SettingsTab>());
            // It is not a repository, so it is not saved as one.
            Assert.Equal([Folder("Orchard")], store.State.OpenTabs);
            Assert.Null(store.State.ActiveTab);

            window.KeyPressQwerty(PhysicalKey.W, RawInputModifiers.Control);
            Assert.Empty(window.Shell.Tabs.OfType<SettingsTab>());
            Assert.False(window.Settings.IsVisible);
            window.KeyPressQwerty(PhysicalKey.Comma, RawInputModifiers.Control);
            Assert.True(window.Settings.IsVisible);
            window.UpdateLayout();
            Click(Named<Button>(window.TabStrip, "Close settings"));
            Assert.False(window.Settings.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    public void AppearanceSettingsApplyAndReset(int theme)
    {
        var settings = new SettingsStore { State = new() { Theme = (ThemePreference)theme } };
        var window = new MainWindow(new Reader(), settings: settings) { Width = 1100, Height = 900 };
        window.Show();
        try
        {
            var model = Open(window, "Appearance");
            var rows = model.Groups.SelectMany(group => group.Rows).OfType<ChoiceRow>().ToDictionary(row => row.Label);
            // Theme differs from its default in this test, and nothing else does.
            Assert.Equal(["Theme"], rows.Values.Where(row => row.IsChanged).Select(row => row.Label));
            Capture(window, $"{window.ActualThemeVariant.Key}-settings-appearance");

            Named<ListBox>(window.Settings, "Tab width").SelectedIndex = 2;
            Assert.Equal(8, settings.State.TabWidth);
            Assert.Equal("        return session.Refresh();", model.Preview[^2].Code);
            Named<ComboBox>(window.Settings, "Code text size").SelectedIndex = 4;
            Assert.Equal(16, settings.State.CodeTextSize);
            Assert.Equal(29.0, window.Resources["CodeLineHeight"]);
            Named<ComboBox>(window.Settings, "Interface size").SelectedIndex = 3;
            window.UpdateLayout();
            Assert.Equal(1.25, Assert.IsType<ScaleTransform>(window.Scaled.LayoutTransform).ScaleX);
            Assert.Equal(41, window.TitleBar.Bounds.Height);
            Capture(window, $"{window.ActualThemeVariant.Key}-settings-large");

            // How diffs are drawn.
            foreach (var name in new[] { "Wrap long lines", "Show spaces and tabs", "Hide changes that only affect spacing" })
            {
                var toggle = Named<ToggleButton>(window.Settings, name);
                toggle.IsChecked = !toggle.IsChecked;
            }
            Assert.Equal((false, true, true),
                (settings.State.WrapLines, settings.State.ShowSpaces, settings.State.HideSpacingChanges));
            Assert.Equal((false, true), ((bool)window.Resources["CodeWrap"]!, (bool)window.Resources["CodeShowSpaces"]!));
            Assert.Equal("→       return·session.Refresh();", model.Preview[^2].Code);
            window.UpdateLayout();
            Click(Named<Button>(window.Settings, "Reset Wrap long lines"));
            Assert.True(settings.State.WrapLines);

            Named<ListBox>(window.Settings, "Theme").SelectedIndex = 0;
            Assert.Equal(ThemeVariant.Default, window.RequestedThemeVariant);
            window.UpdateLayout();
            Click(Named<Button>(window.Settings, "Reset Interface size"));
            Assert.Equal(100, settings.State.InterfaceSize);
            Assert.Null(window.Scaled.LayoutTransform);
            Assert.False(rows["Interface size"].IsChanged);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void SearchCoversEverySection()
    {
        var window = new MainWindow(new Reader(), Trusted("Orchard"));
        window.Show();
        try
        {
            var model = Open(window, "General");
            model.Query = "tab";
            Assert.Equal(["General: Startup", "Appearance: Code and diffs", "Shortcuts: Anywhere"],
                model.Groups.Select(group => group.Name).Where(name => name != "Safety: Trusted repositories"));
            model.Query = "orchard";
            Assert.Equal("Orchard", Assert.Single(Assert.Single(model.Groups).Rows).Label);
            model.Query = "nothing like this";
            Assert.Empty(model.Groups);
            Assert.Equal("No setting matches “nothing like this”.", model.Empty);
            Assert.True(window.Settings.Search.Focus());
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Assert.Equal("General", model.Title);
            Assert.Null(model.Empty);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void StopTrustingCanBeUndone()
    {
        var store = Trusted("Orchard", "Meadow");
        var window = new MainWindow(new Reader(), store) { Width = 1100, Height = 700 };
        window.Show();
        try
        {
            var model = Open(window, "Safety");
            Click(Named<Button>(window.Settings, "Stop trusting, Orchard"));
            Assert.Equal(["Meadow"], store.State.Repositories.Select(r => Path.GetFileName(r.Path)));
            Assert.Equal([Folder("Meadow")], store.State.OpenTabs);
            Assert.Equal("Stopped trusting Orchard", window.Settings.MessageText.Text);
            Assert.True(window.Settings.IsVisible);
            window.UpdateLayout();
            Capture(window, $"{window.ActualThemeVariant.Key}-settings-safety");

            Click(window.Settings.UndoButton);
            Assert.Equal(["Meadow", "Orchard"], store.State.Repositories.Select(r => Path.GetFileName(r.Path)));
            Assert.Equal([Folder("Orchard"), Folder("Meadow")], store.State.OpenTabs);
            Assert.True(window.Settings.IsVisible);
            Assert.Null(model.Message);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void StartingOnAllRepositoriesOpensNoTabs()
    {
        var settings = new SettingsStore { State = new() { Startup = StartupView.AllRepositories } };
        var window = new MainWindow(new Reader(), Trusted("Orchard"), settings);
        window.Show();
        try
        {
            Assert.Equal([window.Shell.Home], window.Shell.Tabs);
            Assert.True(window.Home.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ExportImportAndRestoreAll()
    {
        var folder = Directory.CreateTempSubdirectory("RepoLark-");
        var assigned = new WorkflowAssignments([new(folder.FullName, "w1")]);
        var settings = new SettingsStore { State = new() { TabWidth = 2, Workflows = assigned } };
        var window = new MainWindow(new Reader(), settings: settings) { Height = 700 };
        window.Show();
        try
        {
            var model = Open(window, "About");
            var file = Path.Combine(folder.FullName, "settings.json");
            model.PickExport = model.PickImport = () => Task.FromResult<string?>(file);
            var rows = model.Groups.SelectMany(group => group.Rows).OfType<ActionRow>().ToDictionary(row => row.Button);
            Capture(window, $"{window.ActualThemeVariant.Key}-settings-about");

            await rows["Export"].Run.ExecuteAsync(null);
            Assert.True(File.Exists(file));
            await rows["Restore"].Run.ExecuteAsync(null);
            Assert.Equal(new AppSettings { Workflows = assigned }, settings.State);
            model.UndoCommand.Execute(null);
            Assert.Equal(2, settings.State.TabWidth);

            await rows["Restore"].Run.ExecuteAsync(null);
            await rows["Import"].Run.ExecuteAsync(null);
            Assert.Equal(2, settings.State.TabWidth);
            Assert.True(model.CanUndo);

            await File.WriteAllTextAsync(file, "{ \"TabWidth\": 3 }", TestContext.Current.CancellationToken);
            await rows["Import"].Run.ExecuteAsync(null);
            Assert.Equal("TabWidth has a value RepoLark cannot use. Nothing was changed.", model.Message);
            Assert.False(model.CanUndo);
            Assert.Equal(2, settings.State.TabWidth);

            model.PickImport = () => Task.FromResult<string?>(Path.Combine(folder.FullName, "missing.json"));
            await rows["Import"].Run.ExecuteAsync(null);
            Assert.Equal("Cannot read that file. Nothing was changed.", model.Message);
        }
        finally
        {
            window.Close();
            folder.Delete(recursive: true);
        }
    }

    private static void Capture(Window window, string name)
    {
        window.UpdateLayout();
        using var bitmap = window.CaptureRenderedFrame();
        Assert.NotNull(bitmap);
        if (Environment.GetEnvironmentVariable("REPOLARK_SCREENSHOTS") is { } folder)
            bitmap.Save(Path.Combine(folder, name + ".png"), PngBitmapEncoderOptions.Default);
    }
}
