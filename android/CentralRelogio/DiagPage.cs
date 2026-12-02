using Android.Content;
using Android.Graphics;
using AColor = Android.Graphics.Color;

namespace CentralRelogio;

/// <summary>
/// Última tela, diagnóstico: versão instalada, rota ativa, estado do celular e do túnel VPN, destino do Tailscale, o último
/// erro com a mensagem exata e o botão "Testar agora" (tenta cada caminho na hora).
/// </summary>
sealed class DiagPage(Context ctx, HudState st) : RoundPage(ctx, st)
{
    readonly Context _ctx = ctx;

    RectF Button(float w) { float c = w / 2f; return new RectF(c - w * 0.21f, w * 0.765f, c + w * 0.21f, w * 0.765f + w * 0.1f); }

    protected override void OnTap(float x, float y)
    {
        if (Button(Width).Contains(x, y)) { Hud.Haptic(this, true); St.Test?.Invoke(); }
    }

    static string Route(string kind) => kind switch
    {
        "bt" => "Celular • Bluetooth", "cloud" => "Celular • Nuvem", "wifi" => "Wi‑Fi Local", "tailscale" => "Tailscale 4G", _ => "—",
    };

    string Mark(string kind, string label)
    {
        var r = Diag.Get(kind);
        return label + (r == null ? " ·" : r.Ok ? " ✓" : " ✗");
    }

    protected override void OnDraw(Canvas canvas)
    {
        float w = Width, c = w / 2f, maxW = w * 0.64f;
        var s = St.S;
        var p = PcStore.P(_ctx);
        canvas.DrawColor(Pal.Black);

        Hud.Line(canvas, "Diagnóstico", c, w * 0.115f, w * 0.045f, Pal.Sub, Pal.Body, w * 0.4f);
        Hud.Line(canvas, Diag.Version(_ctx), c, w * 0.2f, w * 0.07f, Pal.Accent, Pal.Num, w * 0.56f, bold: true);

        bool off = PcStore.ChannelLabel(_ctx, s) == "Offline";
        string kind = s.Channel != "" ? s.Channel : PcStore.PhoneKind();
        Hud.Line(canvas, off ? "Sem rota (offline)" : Route(kind), c, w * 0.285f, w * 0.054f, off ? Pal.Bad : Pal.Good, Pal.Body, maxW, bold: true);

        string phone = !Diag.NodeKnown ? "Celular: sem teste ainda"
            : Diag.NodeConnected ? "Celular: ligado" + (PcStore.PhoneNearby && PcStore.BtOn() ? ", por perto (BT)" : ", pela nuvem")
            : "Celular: desligado do relógio";
        Hud.Line(canvas, phone, c, w * 0.35f, w * 0.045f, Diag.NodeKnown && !Diag.NodeConnected ? Pal.Warn : Pal.Text, Pal.Body, maxW);

        bool vpn = Diag.VpnNetwork(_ctx) != null;
        Hud.Line(canvas, vpn ? "Túnel VPN (Tailscale): detectado" : "Túnel VPN (Tailscale): não detectado", c, w * 0.41f, w * 0.045f,
            vpn ? Pal.Good : Pal.Warn, Pal.Body, maxW);

        string? host = p.GetString("host", null), ts = p.GetString("host_ts", null);
        string? target = PcStore.DirectKind(host ?? "") == "tailscale" ? host : ts;
        string dest = target != null ? $"http://{target}:{p.GetInt("port", 5577)}"
            : p.GetString("token", null) == null ? "Sem pareamento direto (Ajustes › Parear)" : "Endereço do Tailscale ainda não conhecido";
        Hud.Line(canvas, dest, c, w * 0.47f, w * 0.042f, target != null ? Pal.Text : Pal.Warn, Pal.Body, maxW);

        Hud.Line(canvas, Mark(PcStore.PhoneKind(), PcStore.PhoneKind() == "bt" ? "BT" : "Nuvem") + "   " + Mark("wifi", "Wi‑Fi") + "   " + Mark("tailscale", "TS"),
            c, w * 0.53f, w * 0.042f, Pal.Sub, Pal.Body, maxW);

        string err = Diag.LastError == null ? "Nenhum erro até agora"
            : Diag.LastError + $" ({Math.Max(0, (Java.Lang.JavaSystem.CurrentTimeMillis() - Diag.LastErrorAt) / 1000)} s atrás)";
        Hud.Block(canvas, err, c, w * 0.635f, w * 0.042f, Diag.LastError == null ? Pal.Sub : Pal.Bad, Pal.Body, maxW);

        var r = Button(w);
        bool busy = St.FlashNow == "Testando…";
        P.SetStyle(Paint.Style.Fill);
        P.Color = Pal.Tint(Pal.Accent, busy ? 60 : 30);
        canvas.DrawRoundRect(r, r.Height() / 2f, r.Height() / 2f, P);
        P.SetStyle(Paint.Style.Stroke);
        P.StrokeWidth = w * 0.007f;
        P.Color = Pal.Tint(Pal.Accent, 200);
        canvas.DrawRoundRect(r, r.Height() / 2f, r.Height() / 2f, P);
        Hud.Line(canvas, busy ? "Testando…" : "Testar agora", c, r.CenterY() + w * 0.02f, w * 0.058f, Pal.Text, Pal.Body, r.Width() - w * 0.06f, bold: true);
    }
}
