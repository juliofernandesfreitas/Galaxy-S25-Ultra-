using System.Globalization;
using ControleVentoinhas;
using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>
/// Gabinete em 3D com a simulação do ar (mesma do programa do PC). As camadas (fluxo de ar, mapa térmico,
/// pressão e CFM) ligam juntas. Tocar numa peça mostra os dados dela.
/// </summary>
public sealed class GabinetePage : LivePage
{
    static readonly CultureInfo Br = new("pt-BR");
    readonly Chassis3DView _view = new();
    readonly FlexLayout _chips = new() { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, Margin = new Thickness(0, 0, 0, 4) };
    // Como o ar aparece + nomes e RPM
    readonly FlexLayout _styleChips = new() { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, Margin = new Thickness(0, 0, 0, 4) };
    readonly List<Button> _styleButtons = new();
    readonly Label _sum = new() { FontFamily = Ui.FontMono, FontSize = 14, TextColor = Ui.Text };
    readonly Label _infoTitle = new() { FontFamily = Ui.FontHudBold, FontSize = 17, TextColor = Ui.Accent };
    readonly Label _info = Ui.Sub("", 14);
    string? _selected;
    readonly View _card;
    bool _gpuWarned;

    // Deitado: só o gabinete, ocupando a tela inteira
    protected override bool ImmersiveLandscape => true;

    protected override void OnLandscape(bool landscape, double height)
    {
        foreach (var child in Body.Children)
            if (child is VisualElement v && v != _card) v.IsVisible = !landscape;
        Body.Padding = landscape ? new Thickness(8, 4) : new Thickness(16, 0, 16, 24);
        _view.MaxSceneHeight = landscape ? height - 16 : double.PositiveInfinity;
    }

    public GabinetePage() : base("Gabinete", "Menu")
    {
        Body.Add(Ui.Sub("Arraste para os lados para girar. Toque numa peça para ver os dados. Camadas ligam juntas; embaixo, o jeito de mostrar o ar e o que vai escrito.", 14));
        Body.Add(new ContentView { HeightRequest = 10 });
        for (int i = 0; i < ChassisScene3D.LayerInfo.Length; i++)
        {
            var layer = ChassisScene3D.LayerInfo[i].Layer;
            var b = Ui.Chip(ChassisScene3D.LayerInfo[i].Short, (_view.Layers & layer) != 0);
            b.FontSize = 12.5; b.Padding = new Thickness(10, 4); b.MinimumHeightRequest = 34;
            b.Clicked += (_, _) =>
            {
                _view.Layers ^= layer;
                try { HapticFeedback.Default.Perform(HapticFeedbackType.Click); } catch { }
                Ui.StyleChip(b, (_view.Layers & layer) != 0);
            };
            _chips.Add(b);
        }
        Body.Add(_chips);
        for (int i = 0; i < ChassisScene3D.StyleInfo.Length; i++)
        {
            var style = ChassisScene3D.StyleInfo[i].Style;
            var b = SmallChip(ChassisScene3D.StyleInfo[i].Short, _view.AirStyle == style, Ui.Teal);
            b.Clicked += (_, _) =>
            {
                _view.AirStyle = style;
                try { HapticFeedback.Default.Perform(HapticFeedbackType.Click); } catch { }
                for (int k = 0; k < _styleButtons.Count; k++) Paint(_styleButtons[k], ChassisScene3D.StyleInfo[k].Style == style, Ui.Teal);
            };
            _styleButtons.Add(b);
            _styleChips.Add(b);
        }
        var names = SmallChip("Nomes", _view.ShowNames, Ui.Yellow);
        names.Clicked += (_, _) => { _view.ShowNames = !_view.ShowNames; Paint(names, _view.ShowNames, Ui.Yellow); };
        var rpm = SmallChip("RPM", _view.ShowFanSpeeds, Ui.Yellow);
        rpm.Clicked += (_, _) => { _view.ShowFanSpeeds = !_view.ShowFanSpeeds; Paint(rpm, _view.ShowFanSpeeds, Ui.Yellow); };
        _styleChips.Add(names);
        _styleChips.Add(rpm);
        // Ar montado na placa de vídeo (mais definição); desligue se aparecer algo estranho
        var gpu = SmallChip("Placa de vídeo", _view.UseGpu, Ui.Accent);
        gpu.Clicked += (_, _) => { _view.UseGpu = !_view.UseGpu; _gpuWarned = false; Paint(gpu, _view.UseGpu, Ui.Accent); };
        _styleChips.Add(gpu);
        Body.Add(_styleChips);
        Body.Add(_card = Ui.Card(_view, 4));
        var mount = new Button { Text = "✣  ASSISTENTE DE MONTAGEM", FontFamily = Ui.FontHudBold, FontSize = 15, CharacterSpacing = 1.6, CornerRadius = 4, HeightRequest = 50, BackgroundColor = Ui.Good, TextColor = Ui.OnAccent, Margin = new Thickness(0, 12, 0, 0) };
        mount.Clicked += async (_, _) => await Shell.Current.GoToAsync("montagem");
        Body.Add(mount);
        Body.Add(Ui.Sub("Mostra onde cada ventoinha fica melhor no gabinete, testando todas as posições na simulação do ar.", 13));
        Body.Add(Ui.Section("Resumo do ar", Ui.Teal));
        Body.Add(Ui.Card(_sum, 14, Ui.Teal));
        Body.Add(Ui.Section("Peça", Ui.Accent));
        Body.Add(Ui.Card(new VerticalStackLayout { Spacing = 6, Children = { _infoTitle, _info } }, 14));
        _view.PartClicked += id => { _selected = id; ShowInfo(); };
        ShowInfo();
    }

    static Button SmallChip(string text, bool on, Color color)
    {
        var b = Ui.Chip(text, on);
        b.FontSize = 12.5; b.Padding = new Thickness(10, 4); b.MinimumHeightRequest = 34;
        Paint(b, on, color);
        return b;
    }

    /// <summary>Chip aceso na cor da opção (azul-esverdeado = estilo do ar, amarelo = o que vai escrito).</summary>
    static void Paint(Button b, bool on, Color color)
    {
        Ui.StyleChip(b, on);
        if (!on) return;
        b.BackgroundColor = color;
        b.BorderColor = color;
    }

    protected override void Render(StatusDto s)
    {
        _view.Update(s);
        if (!_gpuWarned && _view.UseGpu && _view.GpuError is { } err)
        {
            _gpuWarned = true;
            _ = Ui.Toast("A placa de vídeo falhou (" + err + "). O ar voltou a ser montado no processador.");
        }
        var a = _view.Data.Air;
        if (a != null)
            _sum.Text = $"Pressão: {a.Kind} ({a.PressurePa.ToString("0.0", Br)} Pa)\n" +
                        $"Entra: {a.InFansCfm:0} CFM · Sai: {a.OutFansCfm:0} CFM\n" +
                        $"Sem filtro: {a.UnfilteredShare * 100:0}% do ar\n" +
                        $"Ar sai a {a.ExhaustC.ToString("0.0", Br)} °C ({a.Watts:0} W de calor)";
        ShowInfo();
    }

    void ShowInfo()
    {
        var d = _view.Data;
        var a = d.Air;
        static string T(float? v) => v is float t ? $"{t:0} °C" : "--";
        static string W(float? v) => v is float w ? $"{w:0} W" : "--";
        string title = "Toque numa peça", text = a?.Tip ?? "Processador, placa de vídeo, SSD, fonte, ventoinhas ou filtro.";
        if (_selected != null && _selected.StartsWith("fan:") && int.TryParse(_selected[4..], out int i) && a != null && i < a.Fans.Count)
        {
            var ff = a.Fans[i];
            title = ff.Fan.Name;
            text = $"{(ff.Fan.Intake ? "Entrada" : "Saída")} de ar · catálogo {ff.Fan.Cfm:0} CFM, {ff.Fan.MaxRpm:0} RPM\n" +
                   $"Agora: {ff.RpmUsed:0} RPM · {ff.Cfm:0} CFM (livre {ff.FreeCfm:0})";
        }
        else switch (_selected)
        {
            case "cpu": title = d.CpuName; text = $"Temperatura {T(d.CpuT)} · consumo {W(d.CpuW)}\nCooler torre: puxa o ar da frente e joga para a Delta atrás."; break;
            case "gpu": title = d.GpuName; text = $"Temperatura {T(d.GpuT)} · consumo {W(d.GpuW)}\nSolta o calor dentro do gabinete, que sobe para o topo."; break;
            case "ssd": title = string.IsNullOrEmpty(d.SsdName) ? "SSD" : d.SsdName; text = $"Temperatura {T(d.SsdT)}\nFica embaixo da placa de vídeo e recebe o ar quente dela."; break;
            case "psu": title = "Fonte"; text = "Ventoinha virada para baixo: pega ar de fora e não entra na conta da pressão."; break;
            case "hdd": title = "HD"; text = "No fundo, ao lado da fonte. Recebe pouco ar."; break;
            case "filtro": title = "Filtro magnético do topo"; text = "Em cima das 2 saídas. Segura um pouco do ar (~18%)."; break;
        }
        _infoTitle.Text = title;
        _info.Text = text;
    }
}
