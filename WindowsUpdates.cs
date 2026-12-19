using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace PulseRoute;

public sealed partial class MainWindow
{
    private bool _updateInstalling;
    private async void ShowUpdates()
    {
        await _phoneStart;
        var body = new StackPanel { Margin = new Thickness(18) };
        body.Children.Add(new TextBlock { Text = "Aktualizacje VAR Mixer", FontSize = 20, FontWeight = FontWeights.Bold });
        body.Children.Add(new TextBlock { Text = $"Zainstalowana wersja: {AppVersion}\nKonfiguracja jest przechowywana poza folderem programu. Przed aktualizacją powstaje dodatkowa kopia ustawień.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 12) });
        var status = new TextBlock { Text = "Wybierz lokalny plik release.json z nowego pakietu albo podaj adres aktualizacji HTTPS.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
        string? package = null; ReleaseArtifact? selected = null;
        var updateCancel = new CancellationTokenSource();
        var install = Button("Zainstaluj aktualizację"); install.IsEnabled = false;
        void Inspect(string manifestFile)
        {
            var artifact = ReleaseCatalog.Load(manifestFile).Windows;
            if (!Version.TryParse(artifact.Version, out var version)) throw new InvalidDataException("Nieprawidłowa wersja pakietu.");
            if (version <= typeof(MainWindow).Assembly.GetName().Version) { status.Text = "Masz aktualną lub nowszą wersję (pakiet " + version + ")."; package = null; install.IsEnabled = false; return; }
            var file = ReleaseCatalog.ResolveLocal(Path.GetDirectoryName(manifestFile)!, artifact); ReleaseCatalog.Verify(file, artifact);
            var description = FileVersionInfo.GetVersionInfo(file);
            if (description.ProductName != "VAR Mixer Installer" || !file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Plik nie jest instalatorem VAR Mixer.");
            package = file; selected = artifact; status.Text = $"Dostępna wersja {artifact.Version}. Pakiet sprawdzony (SHA-256).\n{file}"; install.IsEnabled = true;
        }
        var local = Button("Wybierz lokalny pakiet aktualizacji…");
        local.Click += (_, _) => { var picker = new OpenFileDialog { Filter = "Opis wydania VAR Mixer|release.json|Pliki JSON|*.json" }; if (picker.ShowDialog(this) == true) try { Inspect(picker.FileName); } catch (Exception ex) { status.Text = ex.Message; install.IsEnabled = false; } };
        body.Children.Add(local);
        body.Children.Add(new TextBlock { Text = "Adres aktualizacji (opcjonalny — na przyszłość):", Margin = new Thickness(0, 14, 0, 4) });
        var feed = new TextBox { Text = _phoneIdentity?.Preferences.UpdateFeed ?? "", MinHeight = 26 }; body.Children.Add(feed);
        var check = Button("Sprawdź i pobierz z podanego adresu");
        check.Click += async (_, _) =>
        {
            check.IsEnabled = local.IsEnabled = false; install.IsEnabled = false; status.Text = "Sprawdzanie i pobieranie…";
            try
            {
                var uri = new Uri(feed.Text.Trim());
                if (_phoneIdentity is not null) { _phoneIdentity.Preferences.UpdateFeed = uri.AbsoluteUri; _phoneIdentity.Save(); }
                var manifest = await ReleaseCatalog.DownloadFeedAsync(uri, Path.Combine(SettingsStore.DataDirectory, "Downloads"), updateCancel.Token, typeof(MainWindow).Assembly.GetName().Version);
                Inspect(manifest);
            }
            catch (Exception ex) { status.Text = ex.Message; }
            finally { check.IsEnabled = local.IsEnabled = true; }
        };
        body.Children.Add(check); body.Children.Add(status); body.Children.Add(install);
        install.Click += async (_, _) =>
        {
            if (package is null || selected is null || _updateInstalling) return;
            if (_recording) { status.Text = "Zatrzymaj i zapisz nagrywanie przed aktualizacją."; return; }
            if (MessageBox.Show("Aktualizacja zamknie mikser i uruchomi instalator. Kontynuować?", "Aktualizacja VAR Mixer", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            if (_recording) { status.Text = "Zatrzymaj i zapisz nagrywanie przed aktualizacją."; return; }
            _updateInstalling = true; IsEnabled = false;
            try {
                ReleaseCatalog.Verify(package, selected);
                await _settingsStore.SaveAsync(CreateSnapshot()); _settingsStore.BackupForUpdate();
                Process.Start(new ProcessStartInfo(package) { UseShellExecute = true }); await ExitApplication();
            } catch (Exception ex) { status.Text = ex.Message; IsEnabled = true; _updateInstalling = false; }
        };
        body.Children.Add(new TextBlock { Text = "Android: na sparowanym telefonie otwórz Pilot → Aktualizacja aplikacji. Komputer udostępnia APK dołączony do tej instalacji.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 0) });
        var dialog = new Window { Title = "Aktualizacje — VAR Mixer", Owner = this, Content = body, Width = 600, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Background, Foreground = Foreground };
        dialog.Closed += (_, _) => updateCancel.Cancel(); dialog.Show();
    }
}
