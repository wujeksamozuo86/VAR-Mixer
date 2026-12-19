using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PulseRoute;

public sealed partial class MainWindow
{
    private RemoteIdentity? _phoneIdentity;
    private PhoneRemoteServer? _phoneRemote;
    private Task _phoneStart = Task.CompletedTask;
    private readonly object _phoneGate = new();
    private readonly Dictionary<string, bool> _virtualMuted = [];
    private readonly Dictionary<string, Button> _recordButtons = [];
    private void StartPhoneRemote()
    {
        _phoneStart = Task.Run(() =>
        {
            try
            {
                var identity = new RemoteIdentity(SettingsStore.DataDirectory);
                lock (_phoneGate)
                {
                    if (_exiting) { identity.Dispose(); return; }
                    _phoneIdentity = identity;
                    if (identity.Preferences.Enabled) StartPhoneListener();
                }
            }
            catch (Exception ex) { DiagnosticLog.Add("Pilot telefonu: " + ex.Message); }
        });
    }
    private void StartPhoneListener()
    {
        if (_phoneIdentity is null || _phoneRemote is not null) return;
        _phoneRemote = new PhoneRemoteServer(_phoneIdentity,
            () => Dispatcher.InvokeAsync(RemoteSnapshot).Task,
            c => Dispatcher.InvokeAsync(() => ApplyRemoteCommand(c)).Task,
            Path.Combine(AppContext.BaseDirectory, "Updates"));
        try { _phoneRemote.Start(); DiagnosticLog.Add("Pilot telefonu: wykrywanie UDP 39410, sterowanie TLS 39411"); }
        catch { _phoneRemote.Dispose(); _phoneRemote = null; throw; }
    }
    private void StopPhoneRemote()
    {
        lock (_phoneGate) { _phoneRemote?.Dispose(); _phoneRemote = null; _phoneIdentity?.Dispose(); _phoneIdentity = null; }
    }
    private MixerRemoteState RemoteSnapshot()
    {
        if (_exiting) throw new InvalidOperationException("Mikser jest zamykany.");
        var channels = _channelViews.Select(c => { var s = c.ToSettings(); return new RemoteChannel("h:" + c.Id, s.Name, "hardware", s.Gain, c.IsMuted, s.Routes.ToArray(), c.IsLive); }).ToList();
        foreach (var pair in _virtualCards)
            channels.Add(new RemoteChannel("v:" + pair.Key, pair.Value.InputName, "virtual", (float)pair.Value.Fader.Value, _virtualMuted.GetValueOrDefault(pair.Key), _virtualRoutes.GetValueOrDefault(pair.Key)?.ToArray() ?? [], true));
        var buses = _outputViews.Select(p => { var levels = _router.GetOutputLevels(p.Key); return new RemoteBus(p.Key, p.Value.NameBox.Text, (float)p.Value.Fader.Value, levels.Left, levels.Right); }).ToArray();
        return new MixerRemoteState(AppVersion, channels.ToArray(), buses, new RemoteRecorder(_recording, _recordBuses.ToArray(), _recorderState.Text));
    }
    private MixerRemoteState ApplyRemoteCommand(RemoteCommand command)
    {
        if (_exiting || _updateInstalling) throw new InvalidOperationException("Mikser jest zamykany lub aktualizowany.");
        if (!float.IsFinite(command.Gain)) throw new ArgumentException("Nieprawidłowa głośność.");
        if (command.Type == "busGain")
        {
            if (!_outputViews.TryGetValue(command.Id, out var output)) throw new ArgumentException("Nieznane wyjście.");
            output.Fader.Value = Math.Clamp(command.Gain, -60, 12); SaveSettings();
        }
        else if (command.Type is "record" or "recordBuses")
        {
            var allowed = _outputViews.Keys.ToHashSet();
            if (command.Buses.Any(b => !allowed.Contains(b))) throw new ArgumentException("Nieznany bus rekordera.");
            if (!_recording)
            {
                _recordBuses.Clear(); foreach (var bus in command.Buses) _recordBuses.Add(bus);
                foreach (var pair in _recordButtons) SetButtonActive(pair.Value, _recordBuses.Contains(pair.Key));
            }
            if (command.Type == "record" && _recording != command.Enabled) ToggleRecording(false);
        }
        else if (command.Id.StartsWith("h:", StringComparison.Ordinal))
        {
            var channel = _channelViews.FirstOrDefault(c => c.Id == command.Id[2..]) ?? throw new ArgumentException("Kanał już nie istnieje.");
            if (command.Type == "mute") channel.SetMuted(command.Enabled);
            else if (command.Type == "channelGain") channel.SetRemoteGain(command.Gain);
            else if (command.Type == "route" && _outputViews.ContainsKey(command.Bus)) channel.SetRemoteRoute(command.Bus, command.Enabled);
            else throw new ArgumentException("Nieobsługiwane polecenie kanału.");
        }
        else if (command.Id.StartsWith("v:", StringComparison.Ordinal))
        {
            var id = command.Id[2..];
            if (!_virtualCards.TryGetValue(id, out var card)) throw new ArgumentException("Wejście już nie istnieje.");
            if (command.Type == "mute") SetVirtualMute(id, command.Enabled);
            else if (command.Type == "channelGain") card.Fader.Value = Math.Clamp(command.Gain, -60, 12);
            else if (command.Type == "route" && card.RouteButtons.TryGetValue(command.Bus, out var button))
            {
                if ((_virtualRoutes.GetValueOrDefault(id)?.Contains(command.Bus) ?? false) != command.Enabled)
                    button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                if ((_virtualRoutes.GetValueOrDefault(id)?.Contains(command.Bus) ?? false) != command.Enabled) throw new InvalidOperationException("Nie udało się uruchomić wejścia.");
                _router.SetMuted(_aonVirtualInputs.Contains(id) ? id : "virtual-" + id, _virtualMuted.GetValueOrDefault(id));
            }
            else throw new ArgumentException("Nieobsługiwane polecenie wejścia.");
        }
        else throw new ArgumentException("Nieobsługiwane polecenie.");
        return RemoteSnapshot();
    }
    private void SetVirtualMute(string id, bool muted)
    {
        _virtualMuted[id] = muted;
        _router.SetMuted(_aonVirtualInputs.Contains(id) ? id : "virtual-" + id, muted);
        if (_virtualCards.TryGetValue(id, out var card)) card.SetMuted(muted);
        SaveSettings();
    }
    private async void ShowPhonePairing()
    {
        await _phoneStart;
        if (_phoneIdentity is null) { MessageBox.Show("Nie można uruchomić pilota. Sprawdź diagnostykę silnika.", "Telefon"); return; }
        var identity = _phoneIdentity;
        var body = new StackPanel { Margin = new Thickness(18) };
        body.Children.Add(new TextBlock { Text = "Telefon jako pilot VAR Mixera", FontSize = 20, FontWeight = FontWeights.Bold });
        body.Children.Add(new TextBlock { Text = "Na telefonie otwórz Pilot → Wyszukaj komputery, wybierz ten komputer i wpisz cały kod poniżej. Kod jest ważny 3 minuty i działa jeden raz.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 10) });
        var enabled = new CheckBox { Content = "Wykrywanie i sterowanie z telefonu w sieci lokalnej", IsChecked = identity.Preferences.Enabled, Foreground = Foreground, Margin = new Thickness(0, 0, 0, 10) };
        enabled.Click += (_, _) =>
        {
            identity.Preferences.Enabled = enabled.IsChecked == true; identity.Save();
            lock (_phoneGate) { if (identity.Preferences.Enabled) { try { StartPhoneListener(); } catch (Exception ex) { MessageBox.Show(ex.Message, "Telefon"); } } else { _phoneRemote?.Dispose(); _phoneRemote = null; } }
        };
        body.Children.Add(enabled);
        var code = new TextBox { IsReadOnly = true, Text = "Kliknij „Nowy kod parowania”", FontSize = 23, Margin = new Thickness(0, 0, 0, 8) }; body.Children.Add(code);
        var make = Button("Nowy kod parowania"); make.Click += (_, _) => code.Text = identity.OpenPairing(); body.Children.Add(make);
        var addresses = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up).SelectMany(n => n.GetIPProperties().UnicastAddresses).Where(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address)).Select(a => a.Address.ToString());
        body.Children.Add(new TextBlock { Text = $"Komputer: {Environment.MachineName}\nAdresy: {string.Join(", ", addresses)}\nW razie pytania Zapory Windows zezwól aplikacji na sieć prywatną.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 12) });
        var phones = new StackPanel();
        void RefreshPhones()
        {
            phones.Children.Clear();
            foreach (var phone in identity.Phones)
            {
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) }; var revoke = Button("Cofnij dostęp");
                revoke.Click += (_, _) => { identity.Revoke(phone.Id); RefreshPhones(); }; DockPanel.SetDock(revoke, Dock.Right); row.Children.Add(revoke); row.Children.Add(new TextBlock { Text = phone.ToString(), VerticalAlignment = VerticalAlignment.Center }); phones.Children.Add(row);
            }
            if (identity.Phones.Length == 0) phones.Children.Add(new TextBlock { Text = "Brak sparowanych telefonów." });
        }
        var refresh = Button("Odśwież sparowane telefony"); refresh.Click += (_, _) => RefreshPhones(); body.Children.Add(refresh); body.Children.Add(phones); RefreshPhones();
        var dialog = new Window { Title = "Telefon — VAR Mixer", Owner = this, Content = body, Width = 600, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Background, Foreground = Foreground };
        dialog.Show();
    }
}
