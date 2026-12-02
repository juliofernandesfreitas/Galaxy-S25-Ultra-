// O mínimo do MAUI que o LiveService e o ConnectionStore usam, em memória (para rodar fora do Android).
global using Microsoft.Maui.Storage;
global using Microsoft.Maui.ApplicationModel;
global using Microsoft.Maui.Devices;
global using Microsoft.Maui.Networking;
using System.Collections.Concurrent;
using ControleVentoinhasMobile.Services;

namespace Microsoft.Maui.Storage
{
    public static class Preferences
    {
        static readonly ConcurrentDictionary<string, object?> D = new();
        public static bool ContainsKey(string key) => D.ContainsKey(key);
        public static void Remove(string key) => D.TryRemove(key, out _);
        public static void Clear() => D.Clear();
        public static T Get<T>(string key, T defaultValue) => D.TryGetValue(key, out var v) && v is T t ? t : defaultValue;
        public static void Set<T>(string key, T value) => D[key] = value;
    }

    public static class SecureStorage
    {
        static readonly ConcurrentDictionary<string, string> D = new();
        public static Task<string?> GetAsync(string key) => Task.FromResult(D.TryGetValue(key, out var v) ? v : null);
        public static Task SetAsync(string key, string value) { D[key] = value; return Task.CompletedTask; }
        public static bool Remove(string key) => D.TryRemove(key, out _);
        public static void RemoveAll() => D.Clear();
    }
}

namespace Microsoft.Maui.ApplicationModel
{
    public static class MainThread
    {
        public static void BeginInvokeOnMainThread(Action action) => ThreadPool.QueueUserWorkItem(_ => { try { action(); } catch (Exception ex) { Console.WriteLine("MainThread: " + ex.Message); } });
    }
}

namespace Microsoft.Maui.Devices
{
    public sealed class FakeVibration { public void Vibrate(TimeSpan duration) { } }
    public static class Vibration { public static FakeVibration Default { get; } = new(); }
    public sealed class FakeDeviceInfo { public string Name => "Galaxy S25 Ultra (teste)"; public string Model => "SM-S938B"; }
    public static class DeviceInfo { public static FakeDeviceInfo Current { get; } = new(); }
}

namespace Microsoft.Maui.Networking
{
    public enum ConnectionProfile { Unknown, Bluetooth, Cellular, Ethernet, WiFi }
    public enum NetworkAccess { Unknown, None, Local, ConstrainedInternet, Internet }
    public sealed class ConnectivityChangedEventArgs : EventArgs { }
    public sealed class FakeConnectivity
    {
        public IEnumerable<ConnectionProfile> ConnectionProfiles { get; set; } = new[] { ConnectionProfile.WiFi };
        public NetworkAccess NetworkAccess { get; set; } = NetworkAccess.Internet;
        public event EventHandler<ConnectivityChangedEventArgs>? ConnectivityChanged;
        public void Raise() => ConnectivityChanged?.Invoke(this, new());
    }
    public static class Connectivity { public static FakeConnectivity Current { get; } = new(); }
}

namespace ControleVentoinhasMobile
{
    /// <summary>No app abre a tela de parear; aqui só anota o motivo (e para a conexão, igual ao app).</summary>
    public static class App
    {
        public static readonly List<string> Pairings = new();
        public static void ShowPairing(string? reason)
        {
            lock (Pairings) Pairings.Add(reason ?? "");
            LiveService.Instance.Stop();
        }
    }
}

namespace ControleVentoinhasMobile.Services
{
    public static class WidgetBridge { public static void OnStatus(StatusDto s) { } public static (StatusDto? Status, DateTime When) Load() => (null, default); }
    public static class ProfileShortcuts { public static void OnStatus(StatusDto s) { } }
    public static class PerfHistory { public static void Add(StatusDto s) { } }
    public static class AlertMonitor
    {
        public static readonly List<string> Notices = new();
        public static void OnStatus(StatusDto s) { }
        public static void OnState(LinkState st) { }
        public static void Notify(int level, string title, string detail, string kind = "pc") { lock (Notices) Notices.Add(title); }
    }
    public static class ConfigBackup { public static void OnStatus(StatusDto s) { } }
}
