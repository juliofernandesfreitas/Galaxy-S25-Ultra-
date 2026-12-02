using System.Net;
using System.Text.Json.Nodes;
using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>
/// Ligar e desligar o PC: suspender, bloquear, reiniciar e desligar (com o aviso de 30 s do PC),
/// ligar pela rede (Wake-on-LAN) e os agendamentos (horário e fim do download).
/// </summary>
public sealed class PowerPage : LivePage
{
    readonly Label _name = Ui.Bold("", 24);
    readonly Label _info = Ui.Sub("", 14);
    readonly ContentView _pending = new();
    readonly Grid _actions = new() { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star) }, RowDefinitions = { new(GridLength.Auto), new(GridLength.Auto) }, ColumnSpacing = 10, RowSpacing = 10, Margin = new Thickness(0, 12, 0, 0) };
    readonly Label _mac = new() { FontFamily = Ui.FontMonoBold, FontSize = 16, TextColor = Ui.Text, HorizontalTextAlignment = TextAlignment.End, VerticalOptions = LayoutOptions.Center };
    readonly Label _wolHint = Ui.Sub("", 13);
    readonly Button _wake = Solid("⏻  Ligar o PC", Ui.Good);
    readonly Switch _skip = NewSwitch(false, Ui.Danger);
    readonly Switch _atOn = NewSwitch(false, Ui.Warn), _skipGame = NewSwitch(true, Ui.Warn), _idle = NewSwitch(false, Ui.Warn);
    readonly TimePicker _at = new() { Format = "HH:mm", FontFamily = Ui.FontMonoBold, FontSize = 15, TextColor = Ui.Warn, Time = TimeSpan.FromHours(1), VerticalOptions = LayoutOptions.Center };
    readonly Label _idleHint = Ui.Sub("Espera a internet ficar parada por 10 min (vale uma vez)", 14);
    readonly View _scheduleCard;
    readonly Label _timerBig = new() { FontFamily = Ui.FontMonoBold, FontSize = 34, TextColor = Ui.Warn, HorizontalTextAlignment = TextAlignment.Center, Text = "--:--" };
    readonly Label _timerText = Ui.Sub("Nada agendado", 14);
    readonly Grid _timerButtons = new() { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star), new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 8, Margin = new Thickness(0, 10, 0, 0) };
    readonly Button _timerCancel = Solid("Cancelar o timer", Ui.Text);
    readonly Label _bootInfo = Ui.Sub("", 13);
    readonly Button _bootBtn = Solid("⇄  Reiniciar no outro sistema", Ui.Orange);
    readonly Button _bootPick = Ui.Outline("Escolher a entrada do outro sistema");
    readonly View _bootCard;
    BootSwitchDto? _boot;
    DateTime? _nextAt;
    IDispatcherTimer? _nextTick;
    PowerDto? _power;
    bool _sync, _oldServer;
    int _secondsLeft;
    IDispatcherTimer? _countdown;

    public PowerPage() : base("Ligar e desligar o PC", "Menu")
    {
        _actions.Add(ActionButton("☾  Suspender", "sleep", Ui.Text), 0, 0);
        _actions.Add(ActionButton("🔒  Bloquear tela", "lock", Ui.Text), 1, 0);
        _actions.Add(ActionButton("⟳  Reiniciar", "restart", Ui.Text), 0, 1);
        _actions.Add(ActionButton("⏻  Desligar", "shutdown", Ui.Danger), 1, 1);
        Body.Add(Ui.Card(new VerticalStackLayout
        {
            Children =
            {
                Ui.Caption("PC conectado"), _name, _info, _pending, _actions,
                Ui.Sub("Sempre pede confirmação. Desligar e reiniciar esperam 30 s e mostram um aviso no PC, que pode ser cancelado lá ou aqui.", 13),
            }
        }, 14, Ui.Danger));

        _bootBtn.Margin = new Thickness(0, 10, 0, 0);
        _bootBtn.Clicked += async (_, _) => await BootSwitchAsync();
        _bootPick.Margin = new Thickness(0, 8, 0, 0);
        _bootPick.IsVisible = false;
        _bootPick.Clicked += async (_, _) => await PickBootEntryAsync();
        _bootCard = Ui.Card(new VerticalStackLayout
        {
            Children =
            {
                Ui.Sub("Reinicia o PC já no outro sistema (Windows ou Debian), só desta vez: a ordem de boot do PC não muda. Confirma aqui e ainda dá para cancelar nos 30 s do aviso.", 13),
                _bootBtn, _bootInfo, _bootPick,
            }
        }, 14, Ui.Orange);
        _bootCard.IsVisible = false;
        Body.Add(Ui.Section("Reiniciar no outro sistema", Ui.Orange));
        Body.Add(_bootCard);

        Body.Add(Ui.Section("Ligar o PC pelo celular", Ui.Good));
        var macRow = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, Padding = new Thickness(0, 10, 0, 4) };
        macRow.Add(new Label { Text = "Placa de rede", FontFamily = Ui.FontBody, FontSize = 16, TextColor = Ui.Text, VerticalOptions = LayoutOptions.Center }, 0, 0);
        macRow.Add(_mac, 1, 0);
        _wake.Margin = new Thickness(0, 12, 0, 0);
        _wake.Clicked += async (_, _) => await WakeAsync();
        Body.Add(Ui.Card(new VerticalStackLayout
        {
            Children =
            {
                Ui.Sub("Liga o PC desligado ou suspenso pelo Wi‑Fi de casa (Wake-on-LAN). O celular guarda o endereço da placa de rede enquanto o PC está ligado.", 14),
                _wake, macRow, _wolHint,
            }
        }, 14, Ui.Good));

        Body.Add(Ui.Section("Agendar", Ui.Warn));
        var atHint = new HorizontalStackLayout { Spacing = 4, Children = { Ui.Sub("Todo dia, às", 14), _at } };
        foreach (var l in atHint.Children.OfType<Label>()) l.VerticalOptions = LayoutOptions.Center;
        _scheduleCard = Ui.Card(new VerticalStackLayout
        {
            Children =
            {
                RowOf("Sem aviso de 30 s", "Desligar, Reiniciar e Reiniciar no outro sistema rodam na hora (2 s) depois da sua confirmação aqui. Cancelar ainda vale nesses 2 s. Vale também no relógio.", _skip),
                Line(),
                RowOf("Desligar o PC no horário", atHint, _atOn),
                Line(),
                RowOf("Não desligar com jogo aberto", "Vale para o horário e para o fim do download", _skipGame),
                Line(),
                RowOf("Desligar quando terminar o download", _idleHint, _idle),
            }
        }, 14, Ui.Warn);
        Body.Add(_scheduleCard);

        Body.Add(Ui.Section("Timer e contagem", Ui.Warn));
        int col = 0;
        foreach (var (label, min) in new[] { ("15 MIN", 15), ("30 MIN", 30), ("1 H", 60), ("2 H", 120) })
        {
            var b = new Button
            {
                Text = label, FontFamily = Ui.FontHudBold, FontSize = 14, CharacterSpacing = 1, CornerRadius = 4, HeightRequest = 46,
                BackgroundColor = Ui.Surface2, TextColor = Ui.Warn, BorderColor = Ui.Warn, BorderWidth = 1.2,
            };
            b.Clicked += async (_, _) => await ScheduleAsync(new JsonObject { ["timerMinutes"] = min });
            _timerButtons.Add(b, col++, 0);
        }
        _timerCancel.Margin = new Thickness(0, 10, 0, 0);
        _timerCancel.IsVisible = false;
        _timerCancel.Clicked += async (_, _) => await ScheduleAsync(new JsonObject { ["timerMinutes"] = null });
        Body.Add(Ui.Card(new VerticalStackLayout
        {
            Children =
            {
                Ui.Caption("Próximo desligamento"), _timerBig, _timerText,
                Ui.Sub("Desligar daqui a:", 14), _timerButtons, _timerCancel,
                Ui.Sub("Widget com a contagem: segure a tela inicial do celular → Widgets → Central do PC → Desligamento do PC. A contagem também aparece na notificação fixa (Alertas → Avisar com o app fechado).", 12),
            }
        }, 14, Ui.Warn));

        _atOn.Toggled += async (_, e) => { if (!_sync) await ScheduleAsync(new JsonObject { ["shutdownAt"] = e.Value ? $"{_at.Time:hh\\:mm}" : null }); };
        _at.PropertyChanged += async (_, e) =>
        {
            if (e.PropertyName == nameof(TimePicker.Time) && !_sync && _atOn.IsToggled)
                await ScheduleAsync(new JsonObject { ["shutdownAt"] = $"{_at.Time:hh\\:mm}" });
        };
        _skip.Toggled += async (_, e) => { if (!_sync) await ScheduleAsync(new JsonObject { ["skipTimer"] = e.Value }); };
        _skipGame.Toggled += async (_, e) => { if (!_sync) await ScheduleAsync(new JsonObject { ["skipIfGame"] = e.Value }); };
        _idle.Toggled += async (_, e) => { if (!_sync) await ScheduleAsync(new JsonObject { ["afterIdleNetwork"] = e.Value }); };
        ShowWol();
    }

    Button ActionButton(string text, string action, Color color)
    {
        var b = new Button
        {
            Text = text.ToUpperInvariant(), FontFamily = Ui.FontHudBold, FontSize = 14, CharacterSpacing = 1.4, CornerRadius = 4, HeightRequest = 54,
            BackgroundColor = Ui.Surface2, TextColor = color, BorderColor = color == Ui.Text ? Ui.HudBorder : color, BorderWidth = 1.5, LineBreakMode = LineBreakMode.TailTruncation,
        };
        b.Clicked += async (_, _) => await ActAsync(action);
        return b;
    }

    protected override int PollSeconds => 3;

    protected override async Task PollAsync()
    {
        if (_oldServer || Api is not { } api) return;
        try
        {
            Show(await api.GetAsync<PowerDto>("/api/power"));
            SetNotice(null);
            await LoadBootAsync(api);
        }
        catch (ApiException e) when (e.Status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
        {
            _oldServer = true;
            _actions.IsEnabled = false;
            _scheduleCard.IsVisible = false;
            SetNotice("Para desligar, reiniciar e agendar pelo celular, atualize o programa do PC (Central do PC 3.5.1 ou mais nova).");
        }
        catch (ApiException e) when (e.Unauthorized) { }
        catch (Exception)
        {
            /* PC desligado ou reiniciando: a tela continua útil para ligar pela rede */
            if (BootSwitch.Message is { } m) _info.Text = m;
        }
    }

    DateTime _bootAt;
    string? _bootError;

    /// <summary>Lê o estado do firmware no PC (roda bcdedit/efibootmgr lá): no máximo a cada 20 s, ou na hora com force.</summary>
    async Task LoadBootAsync(ApiClient api, bool force = false)
    {
        if (!force && _boot != null && (DateTime.Now - _bootAt).TotalSeconds < 20) return;
        try
        {
            var b = await api.GetAsync<BootSwitchDto>("/api/bootswitch");
            _bootAt = DateTime.Now; _bootError = null;
            ShowBoot(b);
        }
        catch (ApiException e) when (e.Status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed) { _boot = null; _bootCard.IsVisible = false; }
        catch (Exception e) when (e is not ApiException { Unauthorized: true })
        {
            _bootError = Friendly(e);
            _bootCard.IsVisible = true;
            _bootInfo.TextColor = Ui.Warn;
            _bootInfo.Text = "Não consegui ler o estado do boot no PC: " + _bootError;
        }
    }

    void ShowBoot(BootSwitchDto b)
    {
        _boot = b;
        _bootCard.IsVisible = true;
        _bootBtn.Text = ("⇄  " + BootSwitch.ButtonText(b.Os)).ToUpperInvariant();
        // O botão fica sempre ativo (a não ser com aviso contando): sem poder, o toque explica o motivo em vez de não fazer nada
        _bootBtn.IsEnabled = _power?.Pending == null;
        // Mais de uma candidata (ou nenhuma achada): o PC pede a escolha na mão. Também dá para trocar a entrada achada.
        _bootPick.IsVisible = b.Entries.Count > 1 || (!b.Available && b.Entries.Count > 0);
        _bootPick.Text = b.Entry is { } cur ? $"Entrada: {cur.Name}{(cur.Auto ? " (automática)" : "")}  ▾" : "Escolher a entrada do outro sistema";
        _bootInfo.TextColor = b.Available ? Ui.SubText : Ui.Warn;
        _bootInfo.Text = !b.Available ? b.Reason ?? "Não dá para reiniciar no outro sistema agora."
            : b.Bitlocker == "on" ? "O BitLocker é suspenso por 1 reinício, para o Windows não pedir a chave de recuperação ao voltar."
            : "";
    }

    async Task PickBootEntryAsync()
    {
        try
        {
            if (_boot is not { } b || b.Entries.Count == 0) return;
            var names = b.Entries.Select(e => $"{e.Name}  {e.Id}").ToList();
            const string auto = "Achar sozinho";
            var pick = await DisplayActionSheetAsync($"Qual entrada do boot é o {BootSwitch.TargetName(b.Target)}?", "Cancelar", null, names.Append(auto).ToArray());
            if (pick == null || pick == "Cancelar") return;
            string? id = pick == auto ? null : b.Entries[names.IndexOf(pick)].Id;
            var r = await Call(a => a.PostAsync<BootSwitchDto>("/api/bootswitch/entry", new { id }));
            if (r == null) return;
            _bootAt = DateTime.Now;
            ShowBoot(r);
            await Ui.Toast(r.Available ? $"Entrada escolhida: {r.Entry?.Name}. Agora o botão reinicia no {BootSwitch.TargetName(r.Target)}." : r.Reason ?? "Ainda não dá para reiniciar no outro sistema.");
        }
        catch (Exception ex) { await Ui.Toast("Não consegui escolher a entrada: " + ex.Message); }
    }

    async Task BootSwitchAsync()
    {
        try
        {
            if (Api is not { } api) { await Ui.Toast("Sem conexão com o PC."); return; }
            _bootBtn.IsEnabled = false;
            _bootInfo.TextColor = Ui.SubText;
            _bootInfo.Text = "Conferindo o boot do PC…";
            await LoadBootAsync(api, force: true); // estado novo na hora do toque
            if (_boot == null) { await Ui.Toast("Esta função precisa do programa do PC atualizado (Central do PC 3.26 ou mais nova)."); return; }
            if (_bootError != null) { await Ui.Toast("Não consegui ler o estado do boot no PC: " + _bootError); return; }
            if (_boot is not { Available: true } b || b.Target is not { Length: > 0 } target)
            {
                await Ui.Toast(_boot.Reason ?? "Não dá para reiniciar no outro sistema agora.");
                return;
            }
            string to = BootSwitch.TargetName(target), pc = _name.Text;
            string msg = $"{Warn30()} Ele reinicia já no {to}. Salve o que estiver aberto.";
            if (_power?.GameRunning == true) msg = "Tem um jogo aberto no PC. " + msg;
            // Etapa 1: diálogo. Etapa 2: digital/PIN. Depois, os 30 s do PC (cancelável aqui e lá).
            if (!await DisplayAlertAsync($"Reiniciar {pc} no {to}?", msg, "Continuar", "Cancelar")) return;
            if (!await SecureConfirm.AskAsync($"Reiniciar no {to}?", "Confirme com a digital"))
            {
                await Ui.Toast(SecureConfirm.LastError is { Length: > 0 } err ? "A confirmação com a digital ou o PIN não passou: " + err : "Confirmação cancelada. Nada foi enviado ao PC.");
                return;
            }
            var r = await Call(a => a.PostAsync<PowerDto>("/api/bootswitch", new { confirm = true }));
            if (r == null) return; // Call já mostrou o erro do PC
            BootSwitch.Begin(target);
            Show(r);
            ShowBoot(b);
            await Ui.Toast(_power?.Schedule?.SkipTimer == true ? $"Pedido enviado: {pc} reinicia no {to} em 2 s." : $"Pedido enviado: {pc} reinicia no {to} em 30 s. Dá para cancelar aqui.");
        }
        catch (Exception ex)
        {
            await Ui.Toast("Não consegui reiniciar no outro sistema: " + ex.Message);
        }
        finally { if (_boot != null) _bootBtn.IsEnabled = _power?.Pending == null; }
    }

    protected override void Render(StatusDto s)
    {
        _name.Text = s.Name.Length > 0 ? s.Name : ConnectionStore.Name;
        if (_power == null) _info.Text = Info(s.UptimeSec, null);
    }

    protected override void OnAppearing()
    {
        _name.Text = LiveService.Instance.Status?.Name is { Length: > 0 } n ? n : ConnectionStore.Name;
        _info.Text = LiveService.Instance.State == LinkState.Online ? Info(LiveService.Instance.Status?.UptimeSec, null)
            : BootSwitch.Message ?? "Sem conexão com o PC (desligado ou fora da rede).";
        base.OnAppearing();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _countdown?.Stop();
        _nextTick?.Stop();
    }

    /// <summary>Mostra a contagem do próximo desligamento (anda de segundo em segundo no celular).</summary>
    void ShowNext(PowerDto p)
    {
        var n = p.Next;
        _timerCancel.IsVisible = p.Schedule?.TimerMinutes != null;
        _timerText.Text = n?.Text ?? "Nada agendado. Escolha um timer ou um horário acima.";
        _nextAt = n?.SecondsLeft is int left ? DateTime.Now.AddSeconds(left) : null;
        _timerBig.TextColor = n?.Kind == "pending" ? Ui.Danger : n?.Kind == "download" ? Ui.Accent : n == null ? Ui.SubText : Ui.Warn;
        TickNext();
        if (_nextTick == null)
        {
            _nextTick = Dispatcher.CreateTimer();
            _nextTick.Interval = TimeSpan.FromSeconds(1);
            _nextTick.Tick += (_, _) => TickNext();
        }
        if (_nextAt != null) _nextTick.Start(); else _nextTick.Stop();
        if (n?.Kind == "download") _timerBig.Text = "⇣";
    }

    void TickNext()
    {
        if (_nextAt is not DateTime at) { _timerBig.Text = "--:--"; return; }
        var left = at - DateTime.Now;
        if (left < TimeSpan.Zero) left = TimeSpan.Zero;
        _timerBig.Text = left.TotalHours >= 1 ? $"{(int)left.TotalHours}:{left.Minutes:00}:{left.Seconds:00}" : $"{left.Minutes:00}:{left.Seconds:00}";
    }

    static string Info(long? uptime, PowerDto? p)
    {
        var parts = new List<string>();
        if ((p?.UptimeSec ?? uptime) is { } up) parts.Add("Ligado há " + Uptime(up));
        if (p?.Os is { Length: > 0 } os) parts.Add(os);
        parts.Add(ConnectionStore.Host);
        return string.Join(" · ", parts);
    }

    static string Uptime(long sec)
    {
        var t = TimeSpan.FromSeconds(sec);
        if (t.TotalDays >= 1) return $"{(int)t.TotalDays} d {t.Hours} h";
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours} h {t.Minutes:00} min";
        return $"{Math.Max(1, t.Minutes)} min";
    }

    string? _savedWol;

    void Show(PowerDto p)
    {
        _power = p;
        _name.Text = p.Name is { Length: > 0 } n ? n : _name.Text;
        _info.Text = Info(null, p);

        // Guarda o endereço da placa para ligar o PC quando ele estiver desligado (só quando muda: gravar a
        // lista de PCs a cada consulta era trabalho à toa na thread da tela)
        string wol = $"{p.Mac}|{p.Broadcast}|{p.Wired}|{p.Adapter}";
        if (wol != _savedWol && WakeOnLan.TryParseMac(p.Mac, out _))
        {
            _savedWol = wol;
            ConnectionStore.UpdateCurrent(pc => { pc.Mac = p.Mac; pc.Broadcast = p.Broadcast; pc.Wired = p.Wired; pc.Adapter = p.Adapter; });
        }
        ShowWol();

        _sync = true;
        var sc = p.Schedule ?? new PowerScheduleDto();
        _atOn.IsToggled = sc.ShutdownAt != null;
        if (TimeSpan.TryParse(sc.ShutdownAt ?? "", out var at)) _at.Time = at;
        _skip.IsToggled = sc.SkipTimer;
        _skipGame.IsToggled = sc.SkipIfGame;
        _idle.IsToggled = sc.AfterIdleNetwork;
        _sync = false;
        ShowNext(p);
        _idleHint.Text = sc.AfterIdleNetwork && p.Network is { } net
            ? $"Agora: {(net.DownKBps is { } k ? $"{k:0} KB/s" : "medindo…")} · parada há {TimeSpan.FromSeconds(net.IdleSec ?? 0):m\\:ss} de 10:00"
            : "Espera a internet ficar parada por 10 min (vale uma vez)";

        if (p.Pending is { } pend && pend.SecondsLeft is { } left)
        {
            _secondsLeft = left;
            ShowPending(pend);
            if (_countdown == null)
            {
                _countdown = Dispatcher.CreateTimer();
                _countdown.Interval = TimeSpan.FromSeconds(1);
                _countdown.Tick += (_, _) =>
                {
                    if (_power?.Pending is not { } pp || _secondsLeft <= 0) { _countdown?.Stop(); return; }
                    _secondsLeft--;
                    ShowPending(pp);
                };
            }
            _countdown.Start();
        }
        else
        {
            _countdown?.Stop();
            _pending.Content = null;
        }
    }

    void ShowPending(PowerPendingDto p)
    {
        string what = p.Target is { Length: > 0 } t ? $"reiniciar no {BootSwitch.TargetName(t)}" : p.Action == "restart" ? "reiniciar" : "desligar";
        var cancel = Solid("Cancelar", Ui.Warn);
        cancel.Margin = new Thickness(0, 8, 0, 0);
        cancel.Clicked += async (_, _) => await SendAsync("cancel");
        _pending.Content = new ContentView
        {
            Margin = new Thickness(0, 10, 0, 0),
            Content = Ui.Card(new VerticalStackLayout
            {
                Children =
                {
                    Ui.Bold(p.Target is { Length: > 0 } ? $"Reiniciando {_name.Text} no {BootSwitch.TargetName(p.Target)} em {Math.Max(0, _secondsLeft)} s" : $"O PC vai {what} em {Math.Max(0, _secondsLeft)} s", 18),
                    Ui.Sub(p.Reason ?? "", 13),
                    cancel,
                }
            }, 12, Ui.Warn)
        };
    }

    void ShowWol()
    {
        var pc = ConnectionStore.WakeTarget() ?? ConnectionStore.Current;
        bool has = WakeOnLan.TryParseMac(pc?.Mac, out _);
        _mac.Text = has ? pc!.Mac!.ToUpperInvariant() : "--";
        _wake.IsEnabled = has;
        _wolHint.Text = !has
            ? "Abra esta tela uma vez com o PC ligado (programa 3.5.1 ou mais novo) para o celular guardar o endereço da placa."
            : pc!.Wired == false
                ? "O PC está no Wi‑Fi: o Wake-on-LAN normalmente só funciona com o PC no cabo de rede."
                : "Na placa ASUS: BIOS → Advanced → APM → Power On By PCI-E = Enabled. Só funciona com o PC no cabo de rede e o celular no Wi‑Fi de casa.";
    }

    CancellationTokenSource? _wakeCts;

    /// <summary>Ligar pela rede: 1) diálogo, 2) contagem de 3 s que dá para cancelar tocando de novo, 3) envia e espera o PC responder.</summary>
    async Task WakeAsync()
    {
        if (_wakeCts != null) { _wakeCts.Cancel(); return; }   // toque durante a contagem cancela
        var pc = ConnectionStore.WakeTarget() ?? ConnectionStore.Current;
        if (pc == null || !WakeOnLan.TryParseMac(pc.Mac, out _)) return;
        if (!ConnectionStore.PhoneOnWifi())
        {
            await Ui.Toast("Ligar o PC pela rede só funciona no Wi‑Fi de casa (o sinal não passa pelo Tailscale).");
            return;
        }
        if (!await DisplayAlertAsync($"Ligar {ConnectionStore.Name}?", "O celular manda o sinal de Wake-on-LAN e espera o PC responder. O app mostra qual sistema subiu (Windows ou Debian).", "Continuar", "Cancelar")) return;
        _wakeCts = new CancellationTokenSource();
        var ct = _wakeCts.Token;
        try
        {
            for (int n = 3; n > 0; n--)
            {
                _wake.Text = $"CANCELAR ({n})";
                await Task.Delay(1000, ct);
            }
        }
        catch (OperationCanceledException)
        {
            _wake.Text = "⏻  LIGAR O PC";
            _wakeCts = null;
            await Ui.Toast("Cancelado. Nada foi enviado.");
            return;
        }
        _wakeCts = null;
        _wake.Text = "⏻  LIGAR O PC";
        _wake.IsEnabled = false;
        try
        {
            await WakeOnLan.SendAsync(pc.Mac!, pc.Broadcast);
            BootSwitch.BeginWake();
            _info.Text = BootSwitch.Message ?? _info.Text;
            await Ui.Toast("Sinal enviado. O app espera o PC responder e avisa qual sistema subiu (Windows ou Debian).");
            LiveService.Instance.RetryNow();
            if (!LiveService.Instance.Running) _ = LiveService.Instance.StartAsync();
        }
        catch (Exception ex) { await Ui.Toast("Não foi possível mandar o sinal: " + ex.Message); }
        finally { _wake.IsEnabled = true; }
    }

    async Task ActAsync(string action)
    {
        string pc = _name.Text;
        var (title, msg, ok) = action switch
        {
            "sleep" => ($"Suspender {pc}?", "O PC dorme em 1,5 s. Para acordar, use Ligar o PC (com cabo de rede) ou o teclado.", "Suspender"),
            "lock" => ($"Bloquear a tela de {pc}?", "Os programas continuam abertos.", "Bloquear"),
            "restart" => ($"Reiniciar {pc}?", Warn30() + " Salve o que estiver aberto.", "Reiniciar"),
            _ => ($"Desligar {pc}?", Warn30() + " Salve o que estiver aberto.", "Desligar"),
        };
        if (_power?.GameRunning == true && action is "restart" or "shutdown")
            msg = "Tem um jogo aberto no PC. " + msg;
        if (!await DisplayAlertAsync(title, msg, ok, "Cancelar")) return;
        if (action is "restart" or "shutdown" && !await SecureConfirm.AskAsync(title, "Confirme com a digital"))
            return;
        await SendAsync(action);
    }

    /// <summary>O que o PC faz depois da confirmação: aviso de 30 s ou, com "Sem aviso de 30 s", 2 s.</summary>
    string Warn30() => _power?.Schedule?.SkipTimer == true
        ? "O PC age em 2 s, sem o aviso de 30 s (opção em Agendar)."
        : "O PC mostra um aviso de 30 s, que pode ser cancelado.";

    async Task SendAsync(string action)
    {
        var r = await Call(a => a.PostAsync<PowerDto>("/api/power", new { action }));
        if (r != null) Show(r);
        if (action == "lock" && r != null) await Ui.Toast("Tela do PC bloqueada.");
        if (action == "sleep" && r != null) await Ui.Toast("O PC está suspendendo.");
    }

    async Task ScheduleAsync(JsonObject body)
    {
        var r = await Call(a => a.PostAsync<PowerDto>("/api/power/schedule", body));
        if (r != null) Show(r);
        else if (_power != null) Show(_power);
    }
}
