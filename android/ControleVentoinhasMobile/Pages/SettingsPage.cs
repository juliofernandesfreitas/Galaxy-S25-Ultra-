using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>Configurações: as do programa do PC (segurança, leitura, avisos, tema) e as deste celular.</summary>
public sealed class SettingsPage : LivePage
{
    readonly Label _pcName = Ui.Bold(size: 17);
    readonly Label _pcInfo = Ui.Sub();
    readonly VerticalStackLayout _pc = new();
    readonly UpdateCard _update = new();
    readonly Label _updateInfo = Ui.Sub("", 13);
    PcSettingsDto? _settings;
    bool _sync;
    // Clima lá fora (PC 3.12.0+)
    readonly View _climaSection = Ui.Section("Clima lá fora", Ui.Orange);
    readonly VerticalStackLayout _clima = new();
    readonly View _climaCard;
    readonly Switch _climaOn = new() { VerticalOptions = LayoutOptions.Center, OnColor = Ui.Accent, ThumbColor = Ui.Text };
    readonly Switch _climaCurvas = new() { VerticalOptions = LayoutOptions.Center, OnColor = Ui.Orange, ThumbColor = Ui.Text };
    readonly Label _climaLimite = new() { FontFamily = Ui.FontMono, FontSize = 15, TextColor = Ui.Text, VerticalOptions = LayoutOptions.Center };
    readonly Label _climaMax = new() { FontFamily = Ui.FontMono, FontSize = 15, TextColor = Ui.Text, VerticalOptions = LayoutOptions.Center };
    readonly Label _climaAgora = Ui.Sub("", 13);
    ClimaDto? _climaDto;
    readonly View _queueRow = BuildQueueRow();

    /// <summary>Fila de comandos sem sinal: quanto tempo um pedido de perfil espera o PC voltar.</summary>
    static View BuildQueueRow()
    {
        var btn = new Button { Text = CommandQueue.Describe(CommandQueue.ExpireMinutes) + "  ▾", FontFamily = Ui.FontHudBold, FontSize = 14, CornerRadius = 4, HeightRequest = 40, BackgroundColor = Ui.Surface2, TextColor = Ui.Accent, BorderColor = Ui.Accent, BorderWidth = 1, Padding = new Thickness(12, 0), VerticalOptions = LayoutOptions.Center };
        btn.Clicked += async (_, _) =>
        {
            var page = Ui.CurrentPage;
            if (page == null) return;
            var pick = await page.DisplayActionSheetAsync("Guardar pedidos de perfil sem sinal por", "Cancelar", null, CommandQueue.Options.Select(CommandQueue.Describe).ToArray());
            if (pick == null || pick == "Cancelar") return;
            int min = CommandQueue.Options.First(o => CommandQueue.Describe(o) == pick);
            CommandQueue.ExpireMinutes = min;
            if (min == 0) CommandQueue.Clear();
            btn.Text = pick + "  ▾";
        };
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 10, Padding = new Thickness(0, 4) };
        g.Add(new VerticalStackLayout { Children = { Ui.Bold("Fila sem sinal", 16), Ui.Sub("Sem conexão com o PC, o pedido de trocar o perfil de ventoinhas espera aqui e é cumprido quando ele voltar (celular e relógio). Desligar, reiniciar, trocar de sistema e overclock nunca esperam.", 13) } }, 0, 0);
        g.Add(btn, 1, 0);
        return g;
    }

    public SettingsPage() : base("Configurações", "Mais")
    {
        Body.Add(_update);
        Body.Add(Ui.Section("Programa do PC"));
        Body.Add(Ui.Card(_pc, 14));

        _climaCard = Ui.Card(_clima, 14, Ui.Orange);
        BuildClima();
        _climaSection.IsVisible = _climaCard.IsVisible = false;
        Body.Add(_climaSection);
        Body.Add(_climaCard);

        Body.Add(Ui.Section("PC conectado", Ui.Teal));
        Body.Add(Ui.Card(new VerticalStackLayout { Spacing = 2, Children = { _pcName, _pcInfo } }, 14, Ui.Teal));
        var change = Ui.Outline("Trocar de PC");
        change.Margin = new Thickness(0, 10, 0, 0);
        change.Clicked += (_, _) => App.ShowConnect();
        Body.Add(change);
        var forget = Ui.Outline("Esquecer este PC");
        forget.TextColor = Ui.Danger;
        forget.Margin = new Thickness(0, 8, 0, 0);
        forget.Clicked += async (_, _) =>
        {
            if (await DisplayAlertAsync("Esquecer este PC?",
                    "O celular apaga o pareamento. Para conectar de novo será preciso um novo código do PC.", "Esquecer", "Cancelar"))
            {
                ConnectionStore.Forget();
                App.ShowConnect();
            }
        };
        Body.Add(forget);

        Body.Add(Ui.Section("Este celular", Ui.Blue));
        Body.Add(Ui.Card(new VerticalStackLayout
        {
            Spacing = 4,
            Children =
            {
                Toggle("Manter a tela ligada", "Útil para deixar o celular como monitor do PC.",
                    ConnectionStore.KeepScreenOn, v => { ConnectionStore.KeepScreenOn = v; DeviceDisplay.Current.KeepScreenOn = v; }),
                Divider(),
                Toggle("Vibrar em alerta", "Vibra quando o PC entra no modo de segurança ou uma ventoinha para.",
                    ConnectionStore.VibrateOnAlert, v => ConnectionStore.VibrateOnAlert = v),
                Divider(),
                _queueRow,
                Divider(),
                Toggle("Digital para comandos perigosos", "Pede a digital, o rosto ou o PIN do celular antes de desligar, reiniciar ou aplicar overclock no PC.",
                    SecureConfirm.Enabled, v => SecureConfirm.Enabled = v),
            }
        }, 14, Ui.Blue));

        Body.Add(Ui.Section("Widget", Ui.Yellow));
        Body.Add(Ui.Card(Ui.Sub("Para ver as temperaturas sem abrir o app: segure o dedo num espaço vazio da tela inicial, toque em Widgets e escolha \"Central do PC\". " +
                                "O widget atualiza a cada minuto (a cada 3 s com o app aberto) e tem botão para trocar de perfil.")));

        Body.Add(Ui.Section("Sobre", Ui.Slate));
        Body.Add(Ui.Section("Tela", Ui.Accent));
        Body.Add(Ui.Card(new VerticalStackLayout
        {
            Children =
            {
                Toggle("Cores vivas (tela P3)", "Gráficos, medidores e o gabinete usam toda a faixa de cores da tela do celular (Display P3), " +
                       "com tons mais fortes. Desligado: cores padrão (sRGB), iguais às do PC.",
                    VividColors.On, v => VividColors.On = v),
                Toggle("Preto puro (AMOLED)", "Fundo preto de verdade: na tela do S25 os pixels pretos ficam apagados, gastando menos bateria, e as cores ficam mais fortes. Vale ao abrir o app de novo.",
                    Ui.Amoled, v => Preferences.Default.Set("amoled", v)),
            }
        }, 14, Ui.Accent));
        Body.Add(Ui.Section("Atualização do app", Ui.Teal));
        var check = Ui.Outline("Procurar atualização agora");
        check.Margin = new Thickness(0, 10, 0, 0);
        check.Clicked += async (_, _) =>
        {
            check.IsEnabled = false;
            _updateInfo.Text = "Procurando na nuvem e no PC…";
            var u = await AppUpdater.CheckAsync(force: true);
            check.IsEnabled = true;
            _updateInfo.Text = u != null ? $"Versão {u.VersionName} disponível (no topo desta tela)."
                : AppUpdater.CloudOk ? $"Você já está com a versão mais nova ({AppInfo.Current.VersionString}). Conferido na nuvem às {DateTime.Now:HH:mm}."
                : "Sem internet para conferir na nuvem agora" + (LiveService.Instance.Api != null ? ", e o PC não tem versão mais nova." : ".");
        };
        Body.Add(Ui.Card(new VerticalStackLayout
        {
            Children =
            {
                Toggle("Atualizar sozinho", "Procura versão nova na nuvem (GitHub) e no PC, baixa pelo Wi‑Fi e instala quando você sai do app. " +
                       "Na primeira vez o Android pede para confirmar; depois atualiza sem perguntar (Android 12 ou mais novo).",
                    AppUpdater.Auto, v => AppUpdater.Auto = v),
                check, _updateInfo,
            }
        }, 14, Ui.Teal));
        Body.Add(Ui.Card(new VerticalStackLayout
        {
            Children =
            {
                Ui.Sub($"Central do PC para Android, versão {AppInfo.Current.VersionString}.\n" +
                       "O controle do PC é pela rede de casa. Fora de casa, só pelo Tailscale (criptografado, sem abrir porta no roteador). " +
                       "A internet só é usada para procurar e baixar versões novas do app."),
            }
        }));
    }

    static View Divider() => new BoxView { HeightRequest = 1, Color = Ui.Border, Margin = new Thickness(0, 6) };

    static View Toggle(string title, string hint, bool value, Action<bool> set)
    {
        var sw = new Switch { IsToggled = value, VerticalOptions = LayoutOptions.Center, OnColor = Ui.Accent, ThumbColor = Ui.Text };
        sw.Toggled += (_, e) => set(e.Value);
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 10, Padding = new Thickness(0, 4) };
        g.Add(new VerticalStackLayout { Children = { Ui.Bold(title, 16), Ui.Sub(hint, 13) } }, 0, 0);
        g.Add(sw, 1, 0);
        return g;
    }

    void BuildClima()
    {
        static Grid Line(string title, string? hint, View right)
        {
            var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 10, Padding = new Thickness(0, 5) };
            var left = new VerticalStackLayout { Children = { Ui.Bold(title, 16) } };
            if (hint != null) left.Add(Ui.Sub(hint, 13));
            g.Add(left, 0, 0);
            g.Add(right, 1, 0);
            return g;
        }
        _clima.Add(Line("Mostrar a temperatura de fora", "Santa Luzia/MG, pelo PC (Open-Meteo).", _climaOn));
        _clima.Add(Line("Subir as curvas nos dias quentes", "As ventoinhas no modo Curva giram um pouco mais quando o ar já entra quente.", _climaCurvas));
        var limite = Line("Começar a subir acima de", null, _climaLimite);
        limite.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () =>
            await AskClima("Começar a subir acima de (°C lá fora, 18 a 40)", _climaDto?.Threshold ?? 28, 18, 40, v => new { threshold = v })) });
        _clima.Add(limite);
        var max = Line("Subir no máximo", "Chega ao máximo 8 °C acima do limite. Segurança e máximo de cada ventoinha continuam valendo.", _climaMax);
        max.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () =>
            await AskClima("Subir no máximo (%, 0 a 30)", _climaDto?.MaxBoost ?? 15, 0, 30, v => new { maxBoost = v })) });
        _clima.Add(max);
        _clima.Add(Divider());
        _clima.Add(_climaAgora);
        _climaOn.Toggled += async (_, e) => { if (!_sync) await SaveClima(new { enabled = e.Value }); };
        _climaCurvas.Toggled += async (_, e) => { if (!_sync) await SaveClima(new { adjustCurves = e.Value }); };
    }

    void ShowClima(ClimaDto c)
    {
        _climaDto = c;
        _climaSection.IsVisible = _climaCard.IsVisible = true;
        _sync = true;
        if (_climaOn.IsToggled != c.Enabled) _climaOn.IsToggled = c.Enabled;
        if (_climaCurvas.IsToggled != c.AdjustCurves) _climaCurvas.IsToggled = c.AdjustCurves;
        _sync = false;
        _climaCurvas.IsEnabled = c.Enabled;
        _climaLimite.Text = $"{c.Threshold:0} °C ✎";
        _climaMax.Text = $"+{c.MaxBoost:0}% ✎";
        string agora;
        if (!c.Enabled) agora = "Desligado.";
        else if (c.Temp is not float t) agora = c.Error ?? "Buscando o clima…";
        else
        {
            agora = $"Agora: {t:0.#} °C, {c.Description?.ToLowerInvariant()}" + (c.TodayMax is float mx ? $", máxima de hoje {mx:0} °C." : ".");
            agora += c.Boost > 0 ? $" Curvas {c.Boost:0}% mais altas." : c.AdjustCurves ? " Curvas normais." : "";
        }
        if (_climaAgora.Text != agora) _climaAgora.Text = agora;
    }

    async Task SaveClima(object body)
    {
        var c = await Call(a => a.PostAsync<ClimaDto>("/api/clima", body));
        if (c != null) ShowClima(c);
        else if (_climaDto != null) ShowClima(_climaDto);
    }

    async Task AskClima(string title, float current, float min, float max, Func<float, object> body)
    {
        var txt = await DisplayPromptAsync("Clima lá fora", title, "Salvar", "Cancelar", initialValue: current.ToString("0"), keyboard: Keyboard.Numeric);
        if (txt == null || !float.TryParse(txt.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v)) return;
        await SaveClima(body(Math.Clamp(v, min, max)));
    }

    protected override void Render(StatusDto s)
    {
        if (s.Clima is { } clima) ShowClima(clima);
        _pcName.Text = ConnectionStore.CurrentOs is { } os ? $"{s.Name} · {os}" : s.Name;
        _pcInfo.Text = $"{ConnectionStore.Host}:{ConnectionStore.Port} · programa versão {s.Version}\n" +
                       (s.Hardware?.Cpu is { } cpu ? $"{cpu}\n" : "") +
                       $"Atualizado às {LiveService.Instance.LastUpdate:HH:mm:ss}";
    }

    protected override void OnAppearing()
    {
        _pcName.Text = ConnectionStore.Title;
        _pcInfo.Text = $"{ConnectionStore.Host}:{ConnectionStore.Port}";
        base.OnAppearing();
    }

    protected override async Task PollAsync()
    {
        var s = await Call(a => a.GetAsync<PcSettingsDto>("/api/settings"), quiet: true);
        if (s != null) ShowPc(s);
    }

    void ShowPc(PcSettingsDto s)
    {
        _settings = s;
        _sync = true;
        _pc.Clear();
        if (s.RestartNeeded == true)
            _pc.Add(new Label { Text = "Reinicie o programa do PC para aplicar o tema.", FontFamily = Ui.FontHudBold, FontSize = 14, TextColor = Ui.Warn, Margin = new Thickness(0, 0, 0, 6) });
        _pc.Add(Row("Proteção de temperatura", $"{s.SafetyTemp:0} °C ✎", "Acima disso todas as ventoinhas vão a 100%.",
            () => Ask("Proteção de temperatura (°C, 60 a 100)", s.SafetyTemp, 60, 100, v => new { safetyTemp = v })));
        _pc.Add(Row("Histerese da proteção", $"{s.SafetyHysteresis:0} °C ✎", "Quanto precisa esfriar para sair da proteção.",
            () => Ask("Histerese (°C, 2 a 20)", s.SafetyHysteresis, 2, 20, v => new { safetyHysteresis = v })));
        _pc.Add(Divider());
        if (s.CpuShown != null)
        {
            _pc.Add(Row("Temperatura da CPU na tela", CpuShownText(s) + " ▾", "Só muda o que aparece (medidor, bandeja, celular). A proteção e as curvas usam sempre o Tctl.", PickCpuAsync));
            _pc.Add(Row("Ajuste da temperatura", $"{(s.CpuOffset ?? 0):+0.#;-0.#;0} °C ✎", "Soma ou subtrai graus da leitura mostrada (−30 a 30), para bater com o Armoury Crate.", AskCpuOffsetAsync));
            _pc.Add(Divider());
        }
        _pc.Add(Row("Leitura dos sensores", $"a cada {Interval(s.IntervalMs)} ▾", null, PickIntervalAsync));
        _pc.Add(Row("Gráfico do PC", $"{s.ChartMinutes} min ✎", null,
            () => Ask("Minutos no gráfico do PC (1 a 60)", s.ChartMinutes, 1, 60, v => new { chartMinutes = (int)v })));
        _pc.Add(Divider());
        _pc.Add(PcToggle("Mostrar ventoinhas e sensores ocultos", null, s.ShowHidden, v => new { showHidden = v }));
        if (s.NotifyHighTemp is { } nh) _pc.Add(PcToggle("Avisar temperatura alta", "Notificação no Windows", nh, v => new { notifyHighTemp = v }));
        if (s.NotifyFanStop is { } nf) _pc.Add(PcToggle("Avisar ventoinha parada", "Notificação no Windows", nf, v => new { notifyFanStop = v }));
        if (s.Autostart is { } au) _pc.Add(PcToggle("Iniciar com o Windows", null, au, v => new { autostart = v }));
        if (s.Theme is { } th) _pc.Add(Row("Tema do programa", th + " ▾", null, PickThemeAsync));
        if (s.AiProvider != null || s.AiConfigured != null)
            _pc.Add(Row("Assistente de IA", (s.AiConfigured == true ? s.AiName ?? s.AiProvider ?? "configurado" : "não configurado"), "Escolha e chave da IA ficam no PC.", null));
        _sync = false;
    }

    static string CpuName(PcSettingsDto? s, string id) => id switch { "ccd" => "CCD1", "socket" => "Soquete", _ => "Tctl" };

    static string CpuShownText(PcSettingsDto s)
    {
        string id = s.CpuShown ?? "tctl";
        var o = s.CpuOptions?.FirstOrDefault(x => x.Id == id);
        return CpuName(s, id) + (o?.Value is { } v ? $" ({v:0.#} °C)" : "");
    }

    async Task PickCpuAsync()
    {
        if (_settings is not { } s) return;
        var opts = s.CpuOptions is { Count: > 0 } l ? l : new List<CpuOptionDto>
        {
            new() { Id = "tctl", Name = "Tctl" }, new() { Id = "ccd", Name = "CCD1" }, new() { Id = "socket", Name = "Soquete" },
        };
        // O PC pode devolver o mesmo sensor (Tctl) nas três opções quando falta CCD1 ou soquete: o nome fixo do id mantém os rótulos únicos
        string Label(CpuOptionDto o) => CpuName(null, o.Id) + (o.Value is { } v ? $" · {v:0.#} °C agora" : " · sem sensor");
        var labels = opts.Select(Label).ToArray();
        var pick = await DisplayActionSheetAsync("Temperatura da CPU na tela", "Cancelar", null, labels);
        int idx = Array.IndexOf(labels, pick);
        var chosen = idx >= 0 ? opts[idx] : null;
        if (chosen == null || chosen.Id == s.CpuShown) return;
        if (chosen.Value == null && !await DisplayAlertAsync("Sem sensor", $"O PC não leu o sensor {chosen.Name} agora. Mostrar mesmo assim?", "Mostrar", "Cancelar")) return;
        await SaveAsync(new { cpuShown = chosen.Id });
    }

    async Task AskCpuOffsetAsync()
    {
        if (_settings is not { } s) return;
        var txt = await DisplayPromptAsync("Ajuste da temperatura", "Graus somados à CPU na tela (−30 a 30). Ex.: -11 ou 2,5",
            "Salvar", "Cancelar", initialValue: (s.CpuOffset ?? 0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture), keyboard: Keyboard.Default);
        if (txt == null) return;
        if (!float.TryParse(txt.Trim().Replace(',', '.').Replace('−', '-'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v))
        { await Ui.Toast("Número inválido."); return; }
        await SaveAsync(new { cpuOffset = Math.Clamp(v, -30, 30) });
    }

    static string Interval(int ms) => ms < 1000 ? $"{ms} ms" : $"{ms / 1000.0:0.#} s";

    View Row(string title, string value, string? hint, Func<Task>? tap)
    {
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 10, Padding = new Thickness(0, 7) };
        var left = new VerticalStackLayout { Children = { Ui.Bold(title, 16) } };
        if (hint != null) left.Add(Ui.Sub(hint, 13));
        g.Add(left, 0, 0);
        g.Add(new Label { Text = value, FontFamily = Ui.FontMono, FontSize = 15, TextColor = tap != null ? Ui.Text : Ui.SubText, VerticalOptions = LayoutOptions.Center }, 1, 0);
        if (tap != null) g.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await tap()) });
        return g;
    }

    View PcToggle(string title, string? hint, bool value, Func<bool, object> body)
    {
        var sw = new Switch { IsToggled = value, VerticalOptions = LayoutOptions.Center, OnColor = Ui.Accent, ThumbColor = Ui.Text };
        sw.Toggled += async (_, e) =>
        {
            if (_sync) return;
            if (!await SaveAsync(body(e.Value))) { _sync = true; sw.IsToggled = !e.Value; _sync = false; }
        };
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 10, Padding = new Thickness(0, 4) };
        var left = new VerticalStackLayout { Children = { Ui.Bold(title, 16) } };
        if (hint != null) left.Add(Ui.Sub(hint, 13));
        g.Add(left, 0, 0);
        g.Add(sw, 1, 0);
        return g;
    }

    async Task Ask(string title, float current, float min, float max, Func<float, object> body)
    {
        var txt = await DisplayPromptAsync("Configurações", title, "Salvar", "Cancelar", initialValue: current.ToString("0"), keyboard: Keyboard.Numeric);
        if (txt == null || !float.TryParse(txt.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v)) return;
        await SaveAsync(body(Math.Clamp(v, min, max)));
    }

    async Task<bool> SaveAsync(object body)
    {
        var s = await Call(a => a.PostAsync<PcSettingsDto>("/api/settings", body));
        if (s == null) return false;
        ShowPc(s);
        return true;
    }

    async Task PickIntervalAsync()
    {
        var options = new[] { 250, 500, 1000, 2000, 3000 };
        var pick = await DisplayActionSheetAsync("Ler os sensores a cada", "Cancelar", null, options.Select(Interval).ToArray());
        int i = Array.FindIndex(options, o => Interval(o) == pick);
        if (i >= 0) await SaveAsync(new { intervalMs = options[i] });
    }

    async Task PickThemeAsync()
    {
        var pick = await DisplayActionSheetAsync("Tema do programa do PC", "Cancelar", null, "Sistema", "Claro", "Escuro");
        if (pick is "Sistema" or "Claro" or "Escuro") await SaveAsync(new { theme = pick });
    }
}
