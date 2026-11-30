using Android.Content;
using Android.Net;

namespace ControleVentoinhasMobile;

/// <summary>
/// O PC fica na rede de casa (Wi‑Fi ou cabo). Quando a internet do Wi‑Fi cai, o Android (no Samsung, a opção
/// "Mudar para dados móveis" do Wi‑Fi inteligente) continua no Wi‑Fi mas manda o tráfego dos apps pelos dados
/// móveis, e por eles o PC não é alcançável: o app dava erro mesmo com o celular no Wi‑Fi de casa.
/// Nesse caso, e só nele, as conexões do app ficam presas no Wi‑Fi. Com o Wi‑Fi normal (ou VPN) não mexe.
/// </summary>
static class LanNetwork
{
    static ConnectivityManager? _cm;
    static long _bound;      // NetworkHandle da rede presa (0 = nenhuma)
    static bool _hasLan;
    static readonly object Gate = new();

    /// <summary>O Wi‑Fi apareceu/sumiu ou o app passou a usar outra rede: vale tentar o PC de novo na hora.</summary>
    public static event Action? Changed;

    public static void Start(Context ctx)
    {
        if (_cm != null) return;
        try
        {
            _cm = ctx.ApplicationContext?.GetSystemService(Context.ConnectivityService) as ConnectivityManager;
            if (_cm == null) return;
            var lan = new NetworkRequest.Builder()
                .AddTransportType(TransportType.Wifi)!
                .AddTransportType(TransportType.Ethernet)!
                .Build()!;
            _cm.RegisterNetworkCallback(lan, new Callback());
            _cm.RegisterDefaultNetworkCallback(new Callback());
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine("LanNetwork: " + ex); }
        Update();
    }

    public static void Update()
    {
        var cm = _cm;
        if (cm == null) return;
        bool changed;
        lock (Gate)
        {
            try
            {
                Network? lan = null;
#pragma warning disable CA1422 // GetAllNetworks: obsoleto no Android 12, mas ainda o jeito simples de listar as redes
                foreach (var n in cm.GetAllNetworks())
#pragma warning restore CA1422
                {
                    var caps = cm.GetNetworkCapabilities(n);
                    if (caps != null && (caps.HasTransport(TransportType.Wifi) || caps.HasTransport(TransportType.Ethernet)))
                    {
                        lan = n;
                        break;
                    }
                }
                var def = cm.ActiveNetwork;
                var defCaps = def == null ? null : cm.GetNetworkCapabilities(def);
                // Rede padrão = dados móveis com o Wi‑Fi conectado (Wi‑Fi "sem internet"): prende no Wi‑Fi
                bool viaMobile = defCaps != null && defCaps.HasTransport(TransportType.Cellular)
                                 && !defCaps.HasTransport(TransportType.Wifi) && !defCaps.HasTransport(TransportType.Vpn);
                var target = lan != null && viaMobile ? lan : null;
                long handle = target?.NetworkHandle ?? 0;
                changed = handle != _bound || (lan != null) != _hasLan;
                if (handle != _bound)
                {
                    cm.BindProcessToNetwork(target);
                    _bound = handle;
                }
                _hasLan = lan != null;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("LanNetwork: " + ex);
                changed = false;
            }
        }
        if (changed) Changed?.Invoke();
    }

    /// <summary>As conexões do app estão presas no Wi‑Fi (internet do Wi‑Fi caiu e o Android foi para os dados móveis).</summary>
    public static bool Bound => _bound != 0;

    sealed class Callback : ConnectivityManager.NetworkCallback
    {
        public override void OnAvailable(Network network) => Update();
        public override void OnLost(Network network) => Update();
        // Muda à toa (força do sinal): Update só avisa quando algo que importa mudou
        public override void OnCapabilitiesChanged(Network network, NetworkCapabilities networkCapabilities) => Update();
    }
}
