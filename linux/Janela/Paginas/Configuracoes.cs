using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ControleVentoinhasMobile.Services;
using QRCoder;

namespace CentralDoPC.Janela;

/// <summary>
/// Aba Configurações: leitura e segurança, aparência, celular (QR code), assistente de IA, ligar/desligar e "Sobre"
/// (drivers do Linux e o que falta para ler tudo).
/// </summary>
public sealed class PaginaConfiguracoes : Pagina
{
    public override string Nome => "Configurações";

    // Leitura e segurança
    static readonly int[] Intervalos = { 250, 500, 1000, 2000, 3000 };
    static readonly int[] MinGrafico = { 1, 5, 10, 30, 60 };
    readonly ComboBox _intervalo = Hud.Combo(new[] { "0,25 s", "0,5 s", "1 s", "2 s", "3 s" }, 2, 120);
    readonly NumericUpDown _seguranca = Num(60, 100), _histerese = Num(2, 20);
    static readonly string[] CpuIds = { "tctl", "ccd", "socket" };
    readonly ComboBox _cpuMostrada = Hud.Combo(new[] { "Tctl (ponto mais quente)", "CCD1 (chip dos núcleos)", "Soquete (sensor da placa)" }, 0, 260);
    readonly NumericUpDown _cpuAjuste = Num(-30, 30);
    readonly ComboBox _grafico = Hud.Combo(new[] { "1 min", "5 min", "10 min", "30 min", "60 min" }, 1, 120);
    readonly ToggleSwitch _avisoTemp = Hud.Toggle(true), _avisoFan = Hud.Toggle(true), _iniciar = Hud.Toggle(true, Hud.Lime);
    // Aparência
    readonly ComboBox _tema = Hud.Combo(new[] { "Escuro", "Claro", "Sistema" }, 0, 140);
    readonly ToggleSwitch _abrirJanela = Hud.Toggle(false);
    readonly TextBlock _temaAviso = Hud.T("", 12, Hud.Warn, wrap: true);
    // Celular
    readonly ToggleSwitch _remoto = Hud.Toggle(false, Hud.Accent);
    readonly NumericUpDown _porta = new() { Minimum = 1024, Maximum = 65534, Increment = 1, FormatString = "0", Width = 130 };
    readonly TextBlock _remotoStatus = Hud.T("", 12.5, Hud.SubText, wrap: true);
    readonly Image _qr = new() { Width = 196, Height = 196 };
    readonly Border _qrBox = new() { Padding = new Thickness(10), CornerRadius = new CornerRadius(12), Background = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left };
    readonly TextBlock _codigo = Hud.Num("— — —", 30, Hud.Accent);
    readonly TextBlock _enderecos = Hud.T("", 12, Hud.SubText, font: Hud.Mono, wrap: true);
    readonly StackPanel _aparelhos = new() { Spacing = 4 };
    readonly StackPanel _celularCorpo = new() { Spacing = 10 };
    // Fora de casa (Tailscale)
    readonly ToggleSwitch _fora = Hud.Toggle(true, Hud.Teal);
    readonly TextBlock _foraStatus = Hud.T("", 12.5, Hud.SubText, wrap: true);
    readonly Button _foraBaixar = Hud.Btn("Como instalar o Tailscale", Icone.Tipo.Download);
    // IA
    readonly ComboBox _provedor = new() { Width = 220 };
    readonly TextBox _chave = new() { PasswordChar = '•', Width = 320, Watermark = "cole a chave aqui" };
    readonly TextBlock _chaveStatus = Hud.T("", 12, Hud.SubText, wrap: true);
    readonly TextBox _geminiModelo = new() { Width = 260 }, _ollamaUrl = new() { Width = 260 }, _ollamaModelo = new() { Width = 200 };
    readonly StackPanel _linhaChave, _linhaGemini, _linhaOllama;
    // Ligar e desligar
    readonly ToggleSwitch _desligarOn = Hud.Toggle(false, Hud.Danger);
    readonly TextBox _desligarHora = new() { Width = 90, Watermark = "01:00", MaxLength = 5 };
    readonly CheckBox _pularJogo = new() { Content = "Não desligar se um jogo estiver aberto" };
    readonly CheckBox _semAviso = new() { Content = "Desligar e reiniciar na hora, sem o aviso de 30 s" };
    readonly CheckBox _redeParada = new() { Content = "Só depois que a internet ficar parada (download terminado)" };
    readonly TextBlock _ligado = Hud.T("", 12, Hud.SubText);
    // Clima lá fora
    readonly ToggleSwitch _climaOn = Hud.Toggle(true, Hud.Sky), _climaCurvas = Hud.Toggle(true, Hud.Orange);
    readonly NumericUpDown _climaLimite = Num(18, 40), _climaMax = Num(0, 30);
    readonly TextBlock _climaAgora = Hud.T("", 12.5, Hud.Text, wrap: true);
    // Reiniciar no outro sistema (3.26)
    readonly ComboBox _bootEntrada = new() { Width = 320, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _bootStatus = Hud.T("Procurando as entradas do firmware…", 12.5, Hud.SubText, wrap: true);
    readonly Button _bootIr = Hud.Btn("Reiniciar no Windows", Icone.Tipo.Atualizar, Hud.Danger);
    JsonElement? _boot;
    // Perfil por jogo (3.25)
    readonly ToggleSwitch _autoOn = Hud.Toggle(false, Hud.Teal);
    readonly ComboBox _jogoGeral = new() { Width = 220, VerticalAlignment = VerticalAlignment.Center };
    readonly StackPanel _jogos = new() { Spacing = 6 };
    JsonElement? _perfis;
    // Sobre
    readonly TextBlock _sobre = Hud.T("", 12.5, Hud.Text, wrap: true);
    // A conta da folga do desenho (taxa do monitor, quadros por segundo, gabinetes), a cada segundo enquanto aparece
    readonly TextBlock _ritmo = Hud.T("", 12, Hud.SubText, wrap: true);
    readonly DispatcherTimer _ritmoTimer;
    Func<double, bool>? _medir;
    readonly StackPanel _drivers = new() { Spacing = 4 };
    readonly StackPanel _notas = new() { Spacing = 6 };
    // Atualização
    readonly TextBlock _atuTexto = Hud.T("", 12.5, Hud.Text, wrap: true);
    readonly Button _atuBtn = Hud.Btn("Atualizar", Icone.Tipo.Download, primary: true);
    readonly Button _procurarBtn = Hud.Btn("Procurar agora", Icone.Tipo.Atualizar);
    readonly ToggleSwitch _atuAuto = Hud.Toggle(false, Hud.Sky);
    Control _atuAutoCampo = null!;
    bool _atuAutoLendo;
    readonly BarraPct _atuBarra = new() { Color = Hud.Sky, Height = 5, IsVisible = false };
    Func<Task>? _atuAcao;
    bool _atuOcupado;

    bool _loading;
    string _qrPayload = "";
    readonly DispatcherTimer _timer;

    static NumericUpDown Num(decimal min, decimal max) => new() { Minimum = min, Maximum = max, Increment = 1, FormatString = "0", Width = 110 };

    public PaginaConfiguracoes()
    {
        // ----- Leitura e segurança -----
        var leitura = new Cartao(Hud.Col(10,
            Hud.CardTitle("Leitura e segurança", "Valem para o controle, o celular e os avisos", Hud.Sky),
            Hud.Field("Ler os sensores a cada", _intervalo, "Mais rápido responde antes; mais devagar gasta menos processador"),
            Hud.Field("Segurança: todas em 100% acima de (°C)", _seguranca, "Vale para CPU e GPU, em qualquer perfil, mesmo pausado"),
            Hud.Field("Voltar ao normal quando cair (°C)", _histerese, "Quanto a temperatura precisa cair para a segurança soltar"),
            Hud.Field("Temperatura da CPU na tela", _cpuMostrada, "A segurança e as curvas usam sempre o Tctl"),
            Hud.Field("Ajuste da CPU na tela (°C)", _cpuAjuste, "Soma só na tela (ex.: −11 para igualar o \"CPU\" do Armoury Crate)"),
            Hud.Field("Minutos no gráfico da aba Ventoinhas", _grafico),
            Hud.Field("Avisar quando esquentar demais", _avisoTemp, "Notificação na área de trabalho"),
            Hud.Field("Avisar quando uma ventoinha parar", _avisoFan),
            Hud.Field("Ligar o controle junto com o computador", _iniciar, "O serviço do systemd (centraldopc.service) fica habilitado")), Hud.Sky);
        _intervalo.SelectionChanged += (_, _) => { if (!_loading) Salvar(new JsonObject { ["intervalMs"] = Intervalos[Math.Max(0, _intervalo.SelectedIndex)] }); };
        _seguranca.ValueChanged += (_, _) => { if (!_loading) Salvar(new JsonObject { ["safetyTemp"] = (double)(_seguranca.Value ?? 85) }); };
        _cpuMostrada.SelectionChanged += (_, _) => { if (!_loading && _cpuMostrada.SelectedIndex >= 0) Salvar(new JsonObject { ["cpuShown"] = CpuIds[_cpuMostrada.SelectedIndex] }); };
        _cpuAjuste.ValueChanged += (_, _) => { if (!_loading) Salvar(new JsonObject { ["cpuOffset"] = (double)(_cpuAjuste.Value ?? 0) }); };
        _histerese.ValueChanged += (_, _) => { if (!_loading) Salvar(new JsonObject { ["safetyHysteresis"] = (double)(_histerese.Value ?? 5) }); };
        _grafico.SelectionChanged += (_, _) => { if (!_loading) Salvar(new JsonObject { ["chartMinutes"] = MinGrafico[Math.Max(0, _grafico.SelectedIndex)] }); };
        _avisoTemp.IsCheckedChanged += (_, _) => { if (!_loading) Salvar(new JsonObject { ["notifyHighTemp"] = _avisoTemp.IsChecked == true }); };
        _avisoFan.IsCheckedChanged += (_, _) => { if (!_loading) Salvar(new JsonObject { ["notifyFanStop"] = _avisoFan.IsChecked == true }); };
        _iniciar.IsCheckedChanged += (_, _) => { if (!_loading) Salvar(new JsonObject { ["autostart"] = _iniciar.IsChecked == true }); };

        // ----- Aparência e janela -----
        var reabrir = Hud.Btn("Reabrir agora", Icone.Tipo.Atualizar);
        reabrir.Click += (_, _) => Reabrir();
        var temaRow = Hud.Row(10, _temaAviso, reabrir);
        temaRow.IsVisible = false;
        var aparencia = new Cartao(Hud.Col(10,
            Hud.CardTitle("Aparência e janela", null, Hud.Slate),
            Hud.Field("Tema", _tema, "Escuro é o CyberHUD de sempre. A troca vale ao reabrir a janela"),
            temaRow,
            Hud.Field("Abrir esta janela ao entrar no Linux", _abrirJanela, "Não precisa para controlar as ventoinhas: o serviço já faz isso sozinho"),
            Hud.Sub("Fechar a janela não para nada: o serviço continua controlando as ventoinhas e atendendo o celular. Atalhos: Ctrl+1 a Ctrl+7 trocam de aba, F12 salva uma foto de cada aba.", 12)), Hud.Slate);
        _abrirJanela.IsChecked = Prefs.AbrirAoEntrar;
        _abrirJanela.IsCheckedChanged += (_, _) =>
        {
            try { Prefs.AbrirAoEntrar = _abrirJanela.IsChecked == true; }
            catch (Exception e) { JanelaPrincipal.Atual?.Aviso("Não mudei a opção", e.Message, true); }
        };
        _tema.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            string t = _tema.SelectedIndex switch { 1 => "Claro", 2 => "Sistema", _ => "Escuro" };
            Prefs.Tema = t;
            Salvar(new JsonObject { ["theme"] = t });
            bool dark = Prefs.Escuro(t);
            temaRow.IsVisible = dark != Hud.Dark;
            _temaAviso.Text = "O tema novo aparece quando a janela abrir de novo.";
        };

        // ----- Celular -----
        _qrBox.Child = _qr;
        var gerar = Hud.Btn("Gerar outro código", Icone.Tipo.Atualizar);
        var esquecer = Hud.Btn("Esquecer todos os celulares", Icone.Tipo.Lixo, Hud.Danger);
        var copiar = Hud.IconBtn(Icone.Tipo.Copiar, "Copiar o código");
        gerar.Click += (_, _) => _ = Acao.Rodar(async api => { var j = await api.PostAsync<JsonElement>("/api/local/pair/new"); Celular(j); }, "Não gerei outro código");
        esquecer.Click += async (_, _) =>
        {
            if (!await Dialogo.Confirmar(JanelaPrincipal.Atual, "Esquecer os celulares", "Os celulares pareados vão precisar ler o QR code de novo. Continuar?", "Esquecer", perigo: true)) return;
            await Acao.Rodar(async api => { var j = await api.PostAsync<JsonElement>("/api/local/devices/forget"); Celular(j); }, "Não esqueci os celulares");
        };
        copiar.Click += async (_, _) =>
        {
            var cb = TopLevel.GetTopLevel(this)?.Clipboard;
            if (cb != null) await cb.SetTextAsync(_codigo.Text?.Replace(" ", "") ?? "");
        };
        var qrInfo = Hud.Col(8,
            Hud.T("CÓDIGO DE PAREAMENTO", 10, Hud.SubText, FontWeight.SemiBold, Hud.Mono),
            Hud.Row(8, _codigo, copiar),
            Hud.Sub("No app do celular: Conectar › Ler QR code. Ou digite o código.", 12.5),
            _enderecos, Hud.Row(8, gerar), Hud.T("CELULARES PAREADOS", 10, Hud.SubText, FontWeight.SemiBold, Hud.Mono), _aparelhos, Hud.Row(8, esquecer));
        var qrRow = Hud.Row(22, _qrBox, qrInfo);
        qrRow.VerticalAlignment = VerticalAlignment.Top;
        _celularCorpo.Children.Add(qrRow);
        var portaRow = Hud.Row(10, _porta, Hud.Btn("Usar esta porta", Icone.Tipo.Check));
        ((Button)portaRow.Children[1]).Click += (_, _) => Remoto(_remoto.IsChecked == true, (int)(_porta.Value ?? 5577));
        _foraBaixar.Click += (_, _) => Hud.Open("https://tailscale.com/download/linux");
        var celular = new Cartao(Hud.Col(10,
            Hud.CardTitle("Celular", "O app Central do PC no Android (Wi-Fi de casa ou Tailscale)", Hud.Accent),
            Hud.Field("Deixar o celular ver e controlar este PC", _remoto, "Abre a porta na rede local. Só celulares pareados com o código entram"),
            Hud.Field("Porta", portaRow),
            _remotoStatus, _celularCorpo,
            Hud.Field("Também fora de casa (Tailscale)", _fora, "Dados móveis ou o Wi-Fi de outro lugar, sem abrir porta no roteador. Só aparelhos da sua conta do Tailscale chegam no PC"),
            _foraStatus, Hud.Row(8, _foraBaixar)), Hud.Accent);
        _remoto.IsCheckedChanged += (_, _) => { if (!_loading) Remoto(_remoto.IsChecked == true, null); };
        _fora.IsCheckedChanged += (_, _) =>
        {
            if (_loading) return;
            var body = new JsonObject { ["away"] = _fora.IsChecked == true };
            _ = Acao.Rodar(async api => Fora(await api.PostAsync<JsonElement>("/api/remote", body)), "Não mudei o acesso fora de casa");
        };

        // ----- IA -----
        _provedor.ItemsSource = new[] { new ComboBoxItem { Content = "Google Gemini", Tag = "Gemini" }, new ComboBoxItem { Content = "Claude (Anthropic)", Tag = "Claude" }, new ComboBoxItem { Content = "IA local (Ollama)", Tag = "Local" } };
        var salvarChave = Hud.Btn("Salvar chave", Icone.Tipo.Check, primary: true);
        var apagarChave = Hud.IconBtn(Icone.Tipo.Lixo, "Apagar a chave salva", Hud.Danger);
        salvarChave.Click += (_, _) =>
        {
            var k = (_chave.Text ?? "").Trim();
            if (k.Length == 0) return;
            Ia(new JsonObject { ["key"] = k, ["keyFor"] = ProvedorAtual() });
            _chave.Text = "";
        };
        apagarChave.Click += (_, _) => Ia(new JsonObject { ["key"] = "", ["keyFor"] = ProvedorAtual() });
        _linhaChave = Hud.Col(6, Hud.Row(8, _chave, salvarChave, apagarChave), _chaveStatus);
        var salvarG = Hud.Btn("Salvar", Icone.Tipo.Check);
        salvarG.Click += (_, _) => Ia(new JsonObject { ["geminiModel"] = _geminiModelo.Text ?? "" });
        _linhaGemini = Hud.Row(8, Hud.T("Modelo", 12.5, Hud.SubText), _geminiModelo, salvarG);
        var salvarO = Hud.Btn("Salvar", Icone.Tipo.Check);
        salvarO.Click += (_, _) => Ia(new JsonObject { ["ollamaUrl"] = _ollamaUrl.Text ?? "", ["ollamaModel"] = _ollamaModelo.Text ?? "" });
        _linhaOllama = Hud.Row(8, Hud.T("Endereço", 12.5, Hud.SubText), _ollamaUrl, Hud.T("Modelo", 12.5, Hud.SubText), _ollamaModelo, salvarO);
        _provedor.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            Ia(new JsonObject { ["provider"] = ProvedorAtual() });
        };
        var ia = new Cartao(Hud.Col(10,
            Hud.CardTitle("Assistente de IA", "Monta perfis, analisa sessões e dá dicas de energia", Hud.Accent),
            Hud.Field("Quem responde", _provedor, "Gemini tem uso grátis; Claude é pago; Ollama roda no próprio PC"),
            _linhaChave, _linhaGemini, _linhaOllama,
            Hud.Sub("A chave fica guardada só neste PC, cifrada, na pasta do serviço (só o administrador lê).", 11.5)), Hud.Accent);

        // ----- Ligar e desligar -----
        var salvarAg = Hud.Btn("Salvar horário", Icone.Tipo.Relogio);
        salvarAg.Click += (_, _) => Agendar();
        var acoes = Hud.Row(8);
        foreach (var (t, a, icon, perigo) in new[] { ("Suspender", "sleep", Icone.Tipo.Relogio, false), ("Bloquear", "lock", Icone.Tipo.OlhoFechado, false), ("Reiniciar", "restart", Icone.Tipo.Atualizar, true), ("Desligar", "shutdown", Icone.Tipo.Desligar, true) })
        {
            var b = Hud.Btn(t, icon, perigo ? Hud.Danger : null);
            string action = a, nome = t.ToLowerInvariant();
            b.Click += async (_, _) =>
            {
                if (perigo && !await Dialogo.Confirmar(JanelaPrincipal.Atual, t + " o PC", _semAviso.IsChecked == true ? $"{t} o PC agora? Roda em 2 segundos, sem o aviso." : $"{t} o PC daqui a 60 segundos? Dá para cancelar na faixa que aparece em cima.", t, perigo: true)) return;
                await Acao.Rodar(api => api.PostAsync<PowerDto>("/api/power", new { action }), "Não consegui " + nome);
            };
            acoes.Children.Add(b);
        }
        var energia = new Cartao(Hud.Col(10,
            Hud.CardTitle("Ligar e desligar", "Horário para desligar sozinho e atalhos", Hud.Danger),
            Hud.Field("Desligar todo dia às", Hud.Row(8, _desligarOn, _desligarHora)),
            _pularJogo, _redeParada, Hud.Row(8, salvarAg), Hud.Separator(), _semAviso,
            Hud.Sub("Com isto ligado, Desligar, Reiniciar e Reiniciar no outro sistema (daqui, do celular e do relógio) rodam logo depois da confirmação do aparelho. O horário e o timer continuam avisando.", 12),
            Hud.Separator(), acoes, _ligado), Hud.Danger);
        _semAviso.IsCheckedChanged += (_, _) =>
        {
            if (_loading) return;
            bool on = _semAviso.IsChecked == true;
            _ = Acao.Rodar(async api => Power(await api.PostAsync<PowerDto>("/api/power/schedule", new { skipTimer = on })), "Não salvei a opção");
        };

        // ----- Reiniciar no outro sistema (3.26) -----
        var bootDeNovo = Hud.Btn("Procurar de novo", Icone.Tipo.Atualizar);
        bootDeNovo.Click += (_, _) => _ = LerBoot();
        _bootIr.IsEnabled = false;
        _bootIr.Click += async (_, _) =>
        {
            if (_boot is not JsonElement b || !b.B("available")) return;
            string alvo = b.S("targetLabel") ?? "o outro sistema";
            if (!await Dialogo.Confirmar(JanelaPrincipal.Atual, "Reiniciar no " + alvo, _semAviso.IsChecked == true ? $"Reiniciar o PC no {alvo}? Salve o que estiver aberto. Reinicia em 2 segundos, sem o aviso." : $"Reiniciar o PC no {alvo}? Salve o que estiver aberto. Aparece um aviso de 30 segundos que dá para cancelar.", "Reiniciar", perigo: true)) return;
            await Acao.Rodar(api => api.PostAsync<JsonElement>("/api/bootswitch", new { confirm = true }), "Não consegui reiniciar no " + alvo);
        };
        _bootEntrada.SelectionChanged += (_, _) =>
        {
            if (_loading || _boot is not JsonElement b) return;
            var ids = b.A("entries").Select(e => e.S("id")).ToList();
            string? id = _bootEntrada.SelectedIndex <= 0 || _bootEntrada.SelectedIndex - 1 >= ids.Count ? null : ids[_bootEntrada.SelectedIndex - 1];
            _ = Acao.Rodar(async api => { await api.PostAsync<JsonElement>("/api/bootswitch/entry", new { id }); await LerBoot(); }, "Não guardei a entrada");
        };
        var boot = new Cartao(Hud.Col(10,
            Hud.CardTitle("Reiniciar no outro sistema", "Reinicia direto no Windows só desta vez (BootNext do UEFI), sem mexer na ordem de boot", Hud.Warn),
            Hud.Field("Entrada do outro sistema", _bootEntrada, "Normalmente achada sozinha pelo efibootmgr"),
            _bootStatus, Hud.Row(8, _bootIr, bootDeNovo),
            Hud.Sub("Antes de reiniciar aparece o aviso de 30 s, que dá para cancelar aqui, no celular ou no relógio. O serviço já roda como administrador, então não precisa de sudo.", 12)), Hud.Warn);

        // ----- Clima lá fora -----
        var climaBtn = Hud.Btn("Atualizar agora", Icone.Tipo.Atualizar);
        climaBtn.Click += (_, _) => _ = Acao.Rodar(async api => ClimaMostrar(await api.PostAsync<ClimaDto>("/api/clima/refresh")), "Não busquei o clima");
        var clima = new Cartao(Hud.Col(10,
            Hud.CardTitle("Clima lá fora", "Temperatura de Santa Luzia/MG pelo Open-Meteo (grátis)", Hud.Orange),
            Hud.Field("Mostrar a temperatura de fora", _climaOn, "Aparece na Telemetria da aba Ventoinhas e no celular"),
            Hud.Field("Subir as curvas nos dias quentes", _climaCurvas, "O ar do quarto já entra quente: as ventoinhas no modo Curva giram um pouco mais"),
            Hud.Field("Começar a subir acima de (°C lá fora)", _climaLimite),
            Hud.Field("Subir no máximo (%)", _climaMax, $"Chega ao máximo {ClimaMaxGraus} °C acima do limite. O máximo de cada ventoinha e a segurança continuam valendo"),
            _climaAgora, Hud.Row(8, climaBtn)), Hud.Orange);
        _climaOn.IsCheckedChanged += (_, _) => { if (!_loading) Clima(new JsonObject { ["enabled"] = _climaOn.IsChecked == true }); };
        _climaCurvas.IsCheckedChanged += (_, _) => { if (!_loading) Clima(new JsonObject { ["adjustCurves"] = _climaCurvas.IsChecked == true }); };
        _climaLimite.ValueChanged += (_, _) => { if (!_loading) Clima(new JsonObject { ["threshold"] = (double)(_climaLimite.Value ?? 28) }); };
        _climaMax.ValueChanged += (_, _) => { if (!_loading) Clima(new JsonObject { ["maxBoost"] = (double)(_climaMax.Value ?? 15) }); };

        // ----- Perfil por jogo (3.25) -----
        var jogos = new Cartao(Hud.Col(10,
            Hud.CardTitle("Perfil por jogo", "Cada jogo com o próprio perfil de ventoinhas; volta ao anterior quando ele fecha", Hud.Teal),
            Hud.Field("Trocar o perfil sozinho", _autoOn, "Quando um jogo abre e no horário da noite (a noite se escolhe no celular)"),
            Hud.Field("Perfil geral de jogo", _jogoGeral, "Para os jogos sem perfil próprio"),
            new TituloHud("Perfil de cada jogo", Hud.Teal), _jogos,
            Hud.Sub("Os jogos aparecem aqui depois de abrir uma vez com a Central ligada. Se você trocar o perfil na mão no meio do jogo, a Central respeita.", 12)), Hud.Teal);
        _autoOn.IsCheckedChanged += (_, _) => { if (!_loading) Auto(new JsonObject { ["enabled"] = _autoOn.IsChecked == true }); };
        _jogoGeral.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            string? sel = _jogoGeral.SelectedIndex <= 0 ? null : _jogoGeral.SelectedItem as string;
            Auto(new JsonObject { ["game"] = sel });
        };

        // ----- Sobre -----
        var github = Hud.Btn("Página do projeto", Icone.Tipo.Download);
        github.Click += (_, _) => Hud.Open("https://github.com/juliofernandesfreitas/Galaxy-S25-Ultra-/releases");
        // Só no Windows (janela nova): no Linux o campo fica escondido
        _atuAutoCampo = Hud.Field("Atualizar sozinho", _atuAuto, "Procura a cada 6 horas e instala com o PC parado");
        _atuAutoCampo.IsVisible = false;
        var sobre = new Cartao(Hud.Col(10,
            Hud.CardTitle("Sobre", "Central do PC para Linux", Hud.Lime),
            _sobre, _ritmo, new TituloHud("Atualizações", Hud.Sky), _atuAutoCampo, _atuTexto, _atuBarra, Hud.Row(8, _atuBtn, _procurarBtn, github),
            new TituloHud("Drivers que o Linux carregou", Hud.Lime), _drivers, new TituloHud("Para ler tudo", Hud.Warn), _notas), Hud.Lime);
        _atuBtn.IsVisible = false;
        _atuBtn.Click += async (_, _) =>
        {
            if (_atuAcao == null || _atuOcupado) return;
            _atuOcupado = true; _atuBtn.IsEnabled = _procurarBtn.IsEnabled = false;
            try { await _atuAcao(); }
            finally { _atuOcupado = false; _atuBtn.IsEnabled = _procurarBtn.IsEnabled = true; }
        };
        _atuAuto.IsCheckedChanged += async (_, _) =>
        {
            if (_atuAutoLendo) return;
            var r = await Acao.Json(api => api.PostAsync<JsonElement>("/api/local/update/auto", new { auto = _atuAuto.IsChecked == true }), "Não consegui mudar a atualização");
            MostrarAtualizacao(r ?? await Acao.Json(api => api.GetAsync<JsonElement>("/api/local/update"), silencioso: true));
        };
        _procurarBtn.Click += async (_, _) =>
        {
            _procurarBtn.IsEnabled = false;
            _atuTexto.Text = "Procurando…";
            var u = await Acao.Json(api => api.PostAsync<JsonElement>("/api/local/update/check"), silencioso: true);
            _procurarBtn.IsEnabled = true;
            MostrarAtualizacao(u);
        };

        var esq = Hud.Col(14, leitura, jogos, clima, aparencia, energia, boot);
        var dir = Hud.Col(14, celular, ia, sobre);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        grid.Children.Add(esq);
        dir.Margin = new Thickness(14, 0, 0, 0);
        Grid.SetColumn(dir, 1);
        grid.Children.Add(dir);
        grid.SizeChanged += (_, e) =>
        {
            bool one = e.NewSize.Width < 1100;
            grid.ColumnDefinitions = new ColumnDefinitions(one ? "*" : "*,*");
            grid.RowDefinitions = new RowDefinitions(one ? "Auto,Auto" : "Auto");
            Grid.SetColumn(dir, one ? 0 : 1); Grid.SetRow(dir, one ? 1 : 0);
            dir.Margin = one ? new Thickness(0, 14, 0, 0) : new Thickness(14, 0, 0, 0);
        };
        Content = Rolagem(grid);
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(4), DispatcherPriority.Background, (_, _) => _ = Info());
        // Enquanto este texto está na tela o relógio dos quadros anda, para medir o monitor
        _ritmoTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) =>
        {
            if (!_ritmo.IsEffectivelyVisible) return;
            Anim.Run(_medir ??= _ => _ritmo.IsEffectivelyVisible && _ritmoTimer!.IsEnabled);
            _ritmo.Text = Anim.Resumo();
        });
    }

    string ProvedorAtual() => _provedor.SelectedItem is ComboBoxItem { Tag: string t } ? t : "Gemini";

    public override void Mostrada()
    {
        _ = Ler();
        _timer.Start();
        _ritmo.Text = Anim.Resumo();
        _ritmoTimer.Start();
    }

    public override void Escondida() { _timer.Stop(); _ritmoTimer.Stop(); }

    async Task Ler()
    {
        if (Api == null) return;
        var s = await Acao.Pegar(api => api.GetAsync<PcSettingsDto>("/api/settings"), silencioso: true);
        if (s != null) Ajustes(s);
        var ai = await Acao.Json(api => api.GetAsync<JsonElement>("/api/local/ai"), silencioso: true);
        if (ai is JsonElement a) IaMostrar(a);
        var p = await Acao.Pegar(api => api.GetAsync<PowerDto>("/api/power"), silencioso: true);
        if (p != null) Power(p);
        var c = await Acao.Pegar(api => api.GetAsync<ClimaDto>("/api/clima"), silencioso: true);
        if (c != null) ClimaMostrar(c);
        if (await Acao.Json(api => api.GetAsync<JsonElement>("/api/profiles"), silencioso: true) is JsonElement pf) Jogos(pf);
        await LerBoot();
        await Info();
        if (!_atuOcupado) MostrarAtualizacao(await Acao.Json(api => api.GetAsync<JsonElement>("/api/local/update"), silencioso: true));
    }

    /// <summary>GET /api/bootswitch: entradas do firmware e se dá para reiniciar no outro sistema.</summary>
    async Task LerBoot()
    {
        if (await Acao.Json(api => api.GetAsync<JsonElement>("/api/bootswitch"), silencioso: true) is not JsonElement b) return;
        _boot = b;
        var entradas = b.A("entries").ToList();
        _loading = true;
        try
        {
            _bootEntrada.ItemsSource = new[] { "Automático (achar sozinho)" }.Concat(entradas.Select(e => $"{e.S("name")}  Boot{e.S("id")}")).ToList();
            var atual = b.O("entry") ?? default;
            int i = atual.ValueKind == JsonValueKind.Object && !atual.B("auto") ? entradas.FindIndex(e => e.S("id") == atual.S("id")) + 1 : 0;
            _bootEntrada.SelectedIndex = Math.Max(0, i);
        }
        finally { _loading = false; }
        string alvo = b.S("targetLabel") ?? "o outro sistema";
        bool ok = b.B("available");
        _bootIr.IsEnabled = ok;
        if (_bootIr.Content is StackPanel sp && sp.Children.OfType<TextBlock>().FirstOrDefault() is { } tb) tb.Text = "Reiniciar no " + alvo;
        _bootStatus.Foreground = ok ? Hud.B(Hud.Good) : Hud.B(Hud.Warn);
        _bootStatus.Text = ok
            ? $"● Pronto: reinicia em \"{(b.O("entry") ?? default).S("name")}\" ({((b.O("entry") ?? default).B("auto") ? "achei sozinho" : "escolhida por você")})."
            : "● " + (b.S("reason") ?? "Não dá para reiniciar no outro sistema agora.");
    }

    void Auto(JsonObject body) =>
        _ = Acao.Rodar(async api => Jogos(await api.PostAsync<JsonElement>("/api/profiles/auto", body)), "Não mudei a troca de perfil");

    /// <summary>Cartão "Perfil por jogo" a partir de GET /api/profiles (auto.games e auto.seen).</summary>
    void Jogos(JsonElement pf)
    {
        _perfis = pf;
        var nomes = pf.A("profiles").Select(p => p.S("name") ?? "").Where(n => n.Length > 0).ToList();
        var auto = pf.O("auto") ?? default;
        var proprios = auto.A("games").ToList();
        _loading = true;
        try
        {
            _autoOn.IsChecked = auto.B("enabled");
            _jogoGeral.ItemsSource = new[] { "(não trocar)" }.Concat(nomes).ToList();
            string? geral = auto.S("game");
            _jogoGeral.SelectedIndex = geral != null && nomes.Contains(geral) ? nomes.IndexOf(geral) + 1 : 0;

            _jogos.Children.Clear();
            var lista = proprios.Select(g => (exe: g.S("exe") ?? "", name: g.S("name") ?? ""))
                .Concat(auto.A("seen").Select(g => (exe: g.S("exe") ?? "", name: g.S("name") ?? "")))
                .Where(g => g.exe.Length > 0).DistinctBy(g => g.exe.ToLowerInvariant()).ToList();
            if (lista.Count == 0) _jogos.Children.Add(Hud.Sub("Nenhum jogo ainda. Abra um jogo e ele aparece aqui.", 12));
            foreach (var (exe, name) in lista)
            {
                string? atual = proprios.FirstOrDefault(g => string.Equals(g.S("exe"), exe, StringComparison.OrdinalIgnoreCase)).S("profile");
                var combo = new ComboBox
                {
                    Width = 220, VerticalAlignment = VerticalAlignment.Center,
                    ItemsSource = new[] { "(perfil geral de jogo)" }.Concat(nomes).ToList(),
                    SelectedIndex = atual != null && nomes.Contains(atual) ? nomes.IndexOf(atual) + 1 : 0,
                };
                string gExe = exe, gName = name.Length > 0 ? name : exe;
                combo.SelectionChanged += (_, _) =>
                {
                    if (_loading || _perfis is not JsonElement cur) return;
                    var arr = new JsonArray();
                    foreach (var g in (cur.O("auto") ?? default).A("games"))
                        if (!string.Equals(g.S("exe"), gExe, StringComparison.OrdinalIgnoreCase))
                            arr.Add(new JsonObject { ["exe"] = g.S("exe"), ["name"] = g.S("name"), ["profile"] = g.S("profile") });
                    var body = new JsonObject();
                    if (combo.SelectedIndex > 0)
                    {
                        arr.Add(new JsonObject { ["exe"] = gExe, ["name"] = gName, ["profile"] = combo.SelectedItem as string });
                        body["enabled"] = true;
                    }
                    body["games"] = arr;
                    Auto(body);
                };
                var nome = Hud.T(gName, 12.5, Hud.Text);
                nome.Width = 220; nome.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis; nome.VerticalAlignment = VerticalAlignment.Center;
                _jogos.Children.Add(Hud.Row(10, new Icone(Icone.Tipo.Play, Hud.Teal) { Width = 14, Height = 14 }, nome, combo,
                    Hud.T(gExe, 11, Hud.SubText, font: Hud.Mono)));
            }
        }
        finally { _loading = false; }
    }

    async Task Info()
    {
        var j = await Acao.Json(api => api.GetAsync<JsonElement>("/api/local/info"), silencioso: true);
        if (j is JsonElement info) { Celular(info); Sobre(info); }
        var fora = await Acao.Json(api => api.GetAsync<JsonElement>("/api/remote"), silencioso: true);
        if (fora is JsonElement f) Fora(f);
    }

    /// <summary>Fora de casa: o que falta para o celular conectar pelos dados móveis (GET /api/remote).</summary>
    void Fora(JsonElement r)
    {
        bool away = r.B("away");
        _loading = true;
        _fora.IsChecked = away;
        _loading = false;
        var ts = r.O("tailscale");
        bool installed = ts?.B("installed") == true, running = ts?.B("running") == true;
        string? ip = ts?.S("ip") ?? ts?.S("ipv6");
        bool server = _remoto.IsChecked == true;
        (string texto, Color cor) = !away ? ("Desligado: o celular só conecta no Wi-Fi de casa.", Hud.SubText)
            : !server ? ("Ligue \"Deixar o celular ver e controlar este PC\" para usar também fora de casa.", Hud.SubText)
            : running ? ($"● Pronto: pelo Tailscale o celular acha este PC em {ip} (dados móveis ou outro Wi-Fi). No celular, deixe o Tailscale ligado com a mesma conta.", Hud.Good)
            : installed ? ("● O Tailscale está instalado, mas desligado ou sem conta. No terminal: sudo tailscale up (e entre na mesma conta do celular).", Hud.Warn)
            : ("Para usar pelos dados móveis: instale o Tailscale (grátis) neste PC e no celular e entre com a mesma conta nos dois. Não precisa abrir porta no roteador.", Hud.SubText);
        _foraStatus.Text = texto;
        _foraStatus.Foreground = Hud.B(cor);
        _foraBaixar.IsVisible = away && !installed;
    }

    void Ajustes(PcSettingsDto s)
    {
        _loading = true;
        try
        {
            _intervalo.SelectedIndex = Math.Max(0, Array.IndexOf(Intervalos, s.IntervalMs));
            _seguranca.Value = (decimal)s.SafetyTemp;
            _histerese.Value = (decimal)s.SafetyHysteresis;
            _cpuMostrada.SelectedIndex = Math.Max(0, Array.IndexOf(CpuIds, s.CpuShown ?? "tctl"));
            _cpuAjuste.Value = (decimal)(s.CpuOffset ?? 0);
            _grafico.SelectedIndex = Math.Max(0, Array.IndexOf(MinGrafico, s.ChartMinutes));
            _avisoTemp.IsChecked = s.NotifyHighTemp ?? true;
            _avisoFan.IsChecked = s.NotifyFanStop ?? true;
            _iniciar.IsChecked = s.Autostart ?? true;
            _iniciar.IsEnabled = s.Autostart != null;
            _tema.SelectedIndex = Prefs.Tema switch { "Claro" => 1, "Sistema" => 2, _ => 0 };
        }
        finally { _loading = false; }
    }

    void Salvar(JsonObject body) => _ = Acao.Rodar(async api =>
    {
        var s = await api.PostAsync<PcSettingsDto>("/api/settings", body);
        Ajustes(s);
    }, "Não salvei a configuração");

    // ----- Clima lá fora -----

    const int ClimaMaxGraus = 8;

    void Clima(JsonObject body) => _ = Acao.Rodar(async api => ClimaMostrar(await api.PostAsync<ClimaDto>("/api/clima", body)), "Não salvei o clima");

    void ClimaMostrar(ClimaDto c)
    {
        _loading = true;
        try
        {
            _climaOn.IsChecked = c.Enabled;
            _climaCurvas.IsChecked = c.AdjustCurves;
            _climaLimite.Value = (decimal)c.Threshold;
            _climaMax.Value = (decimal)c.MaxBoost;
            _climaCurvas.IsEnabled = c.Enabled;
            _climaLimite.IsEnabled = _climaMax.IsEnabled = c.Enabled && c.AdjustCurves;
        }
        finally { _loading = false; }
        _climaAgora.Text = ClimaTexto(c);
    }

    public static string ClimaTexto(ClimaDto c)
    {
        if (!c.Enabled) return "Desligado.";
        if (c.Temp is not float t) return c.Error ?? "Buscando o clima…";
        string s = $"Agora: {t:0.#} °C, {c.Description?.ToLowerInvariant()}";
        if (c.Apparent is float a) s += $", sensação {a:0} °C";
        if (c.Humidity is float h) s += $", umidade {h:0}%";
        if (c.TodayMax is float mx) s += $". Máxima de hoje {mx:0} °C";
        s += ".\n" + (c.Boost > 0 ? $"Curvas {c.Boost:0}% mais altas agora." : c.AdjustCurves ? $"Curvas normais (sobem acima de {c.Threshold:0} °C)." : "Curvas normais (reforço desligado).");
        if (c.When is DateTime w) s += $" Atualizado às {w.ToLocalTime():HH:mm}.";
        if (c.Error != null) s += "\n" + c.Error;
        return s;
    }

    // ----- Celular -----

    void Remoto(bool enabled, int? port)
    {
        var body = new JsonObject { ["enabled"] = enabled };
        if (port != null) body["port"] = port;
        _remotoStatus.Text = enabled ? "Ligando…" : "Desligando…";
        _ = Acao.Rodar(async api =>
        {
            await api.PostAsync<JsonElement>("/api/local/remote", body);
            // O servidor reinicia depois de responder: a janela reconecta sozinha
            await Task.Delay(1500);
            Conexao.Atual.Restart();
            await Task.Delay(1500);
            await Info();
        }, "Não mudei o acesso do celular");
    }

    void Celular(JsonElement info)
    {
        if (info.O("remote") is not JsonElement r) return;
        bool on = r.B("enabled");
        _loading = true;
        _remoto.IsChecked = on;
        if (!_porta.IsFocused) _porta.Value = (decimal)(r.N("port") ?? 5577);
        _loading = false;
        string? err = r.S("error");
        bool running = r.B("running");
        int clients = (int)(r.N("clients") ?? 0);
        _remotoStatus.Text = !on ? "Desligado: o serviço só atende esta janela (127.0.0.1)." :
            err != null ? "Não abriu a porta: " + err :
            running ? $"Aberto na porta {r.N("port"):0}" + (clients > 0 ? $" · {clients} celular(es) conectado(s) agora" : "") : "Abrindo…";
        _remotoStatus.Foreground = Hud.B(err != null ? Hud.Danger : on && running ? Hud.Good : Hud.SubText);
        _celularCorpo.IsVisible = on;
        var addrs = r.Strs("addresses").ToList();
        string code = r.S("code") ?? "";
        _codigo.Text = code.Length == 6 ? $"{code[..3]} {code[3..]}" : code;
        _enderecos.Text = addrs.Count == 0 ? "Sem rede local: conecte o PC no Wi-Fi ou no cabo." : "Endereços: " + string.Join("  ·  ", addrs.Select(a => $"{a}:{r.N("port"):0}"));
        _aparelhos.Children.Clear();
        var devs = r.A("devices").ToList();
        if (devs.Count == 0) _aparelhos.Children.Add(Hud.Sub("Nenhum ainda.", 12));
        foreach (var d in devs)
        {
            string when = DateTime.TryParse(d.S("pairedAt"), out var dt) ? "pareado " + dt.ToString("dd/MM/yyyy") : "";
            bool online = d.B("online");
            string seen = online ? "conectado agora" : d.S("seen") is { Length: > 0 } sv ? "último acesso: " + sv : "";
            if (d.B("lastAway")) seen += " (fora de casa)";
            string did = d.S("id") ?? "", nome = d.S("name") ?? "Celular";
            var tirar = Hud.IconBtn(Icone.Tipo.Lixo, "Desconectar só este aparelho", Hud.Danger);
            tirar.IsVisible = did.Length > 0;
            tirar.Click += async (_, _) =>
            {
                if (!await Dialogo.Confirmar(JanelaPrincipal.Atual, "Desconectar aparelho", $"Desconectar \"{nome}\"? Ele vai precisar ler o QR code de novo. Os outros continuam pareados.", "Desconectar", perigo: true)) return;
                await Acao.Rodar(async api => { await api.DeleteAsync<JsonElement>("/api/devices/" + Uri.EscapeDataString(did)); await Info(); }, "Não desconectei o aparelho");
            };
            _aparelhos.Children.Add(Hud.Row(8, new Icone(Icone.Tipo.Celular, online ? Hud.Good : Hud.Accent) { Width = 14, Height = 14 },
                Hud.T(nome, 12.5), Hud.T(when + (seen.Length > 0 ? "  ·  " + seen : ""), 11, Hud.SubText, font: Hud.Mono), tirar));
        }
        string name = info.S("name") ?? Environment.MachineName;
        // id: identidade deste sistema (o celular guarda um pareamento para o Linux e outro para o Windows do mesmo PC)
        string id = r.S("id") is { Length: > 0 } rid ? $"&id={Uri.EscapeDataString(rid)}&os=Linux" : "";
        string payload = $"cventoinhas://pair?hosts={string.Join(",", addrs)}&port={r.N("port"):0}&code={code}&name={Uri.EscapeDataString(name)}{id}";
        if (on && code.Length > 0 && payload != _qrPayload)
        {
            _qrPayload = payload;
            try
            {
                using var gen = new QRCodeGenerator();
                using var data = gen.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
                var png = new PngByteQRCode(data).GetGraphic(8, new byte[] { 8, 12, 21, 255 }, new byte[] { 255, 255, 255, 255 }, true);
                _qr.Source = new Bitmap(new MemoryStream(png));
            }
            catch { _qr.Source = null; }
        }
    }

    // ----- IA -----

    void IaMostrar(JsonElement a)
    {
        _loading = true;
        try
        {
            string prov = a.S("provider") ?? "Gemini";
            _provedor.SelectedItem = ((IEnumerable<ComboBoxItem>)_provedor.ItemsSource!).FirstOrDefault(i => (string)i.Tag! == prov);
            bool local = prov == "Local";
            _linhaChave.IsVisible = !local;
            _linhaGemini.IsVisible = prov == "Gemini";
            _linhaOllama.IsVisible = local;
            bool has = prov == "Claude" ? a.B("hasClaudeKey") : a.B("hasGeminiKey");
            _chaveStatus.Text = local ? "" : has ? "✓ chave salva" : "sem chave";
            _chaveStatus.Foreground = Hud.B(has ? Hud.Good : Hud.Warn);
            if (!_geminiModelo.IsFocused) _geminiModelo.Text = a.S("geminiModel");
            if (!_ollamaUrl.IsFocused) _ollamaUrl.Text = a.S("ollamaUrl");
            if (!_ollamaModelo.IsFocused) _ollamaModelo.Text = a.S("ollamaModel");
            if (a.S("missing") is string miss && !local) _chaveStatus.Text += " · " + miss;
        }
        finally { _loading = false; }
    }

    void Ia(JsonObject body) => _ = Acao.Rodar(async api => IaMostrar(await api.PostAsync<JsonElement>("/api/local/ai", body)), "Não salvei a IA");

    // ----- Ligar e desligar -----

    void Power(PowerDto p)
    {
        _loading = true;
        var s = p.Schedule;
        _desligarOn.IsChecked = s?.ShutdownAt != null;
        if (!_desligarHora.IsFocused) _desligarHora.Text = s?.ShutdownAt ?? "01:00";
        _pularJogo.IsChecked = s?.SkipIfGame ?? true;
        _semAviso.IsChecked = s?.SkipTimer ?? false;
        _redeParada.IsChecked = s?.AfterIdleNetwork ?? false;
        _loading = false;
        string up = p.UptimeSec is long u ? $"{u / 86400} d {u % 86400 / 3600} h {u % 3600 / 60} min" : "—";
        _ligado.Text = $"Ligado há {up}" + (p.Os != null ? $" · {p.Os}" : "") + (p.GameRunning ? " · jogo aberto agora" : "");
    }

    void Agendar()
    {
        string? at = _desligarOn.IsChecked == true ? (_desligarHora.Text ?? "").Trim() : null;
        var body = new JsonObject { ["shutdownAt"] = at, ["skipIfGame"] = _pularJogo.IsChecked == true, ["afterIdleNetwork"] = _redeParada.IsChecked == true };
        _ = Acao.Rodar(async api =>
        {
            Power(await api.PostAsync<PowerDto>("/api/power/schedule", body));
            JanelaPrincipal.Atual?.Aviso("Horário salvo", at == null ? "O PC não vai desligar sozinho." : $"O PC desliga sozinho às {at} (avisa 60 s antes).");
        }, "Não salvei o horário");
    }

    // ----- Sobre -----

    string _sobreForma = "";
    void Sobre(JsonElement info)
    {
        var drivers = info.Strs("drivers").ToList();
        var notes = info.Strs("notes").ToList();
        string forma = string.Join("|", drivers) + "#" + string.Join("|", notes) + info.S("version") + info.N("pid");
        if (forma == _sobreForma) return;
        _sobreForma = forma;
        string started = DateTime.TryParse(info.S("startedAt"), out var st) ? st.ToString("dd/MM HH:mm") : "—";
        _sobre.Text = $"Janela {AppInfo.Version} · serviço {info.S("version")} (processo {info.N("pid"):0}, rodando desde {started})\n" +
                      $"{info.S("os")} · PC \"{info.S("name")}\"" + (info.B("simulated") ? "\nPC SIMULADO (teste): as leituras não são de verdade." : "");
        _drivers.Children.Clear();
        if (drivers.Count == 0) _drivers.Children.Add(Hud.Sub("Nenhum sensor de placa encontrado.", 12));
        var row = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var d in drivers)
        {
            var chip = Hud.Chip(d, Hud.Lime, size: 10.5);
            chip.Margin = new Thickness(0, 0, 6, 6);
            row.Children.Add(chip);
        }
        _drivers.Children.Add(row);
        _notas.Children.Clear();
        if (notes.Count == 0) _notas.Children.Add(Hud.T("✓ Tudo certo: placa-mãe, processador, discos e placa de vídeo estão sendo lidos.", 12.5, Hud.Good, wrap: true));
        foreach (var n in notes) _notas.Children.Add(Hud.ComIcone(new Icone(Icone.Tipo.Alerta, Hud.Warn) { Width = 14, Height = 14 }, Hud.T(n, 12.5, Hud.Text, wrap: true), 8));
    }

    static void Reabrir() => Atualizacao.Reabrir();

    // ----- Atualização -----

    void MostrarAtualizacao(JsonElement? resp)
    {
        string? servico = Conexao.Atual.Info?.S("version");
        _atuAcao = null;
        _atuBtn.IsVisible = false;
        _atuTexto.Foreground = Hud.B(Hud.Text);
        if (Atualizacao.ServicoAtrasado(servico))
        {
            // AppImage novo com o serviço da versão anterior instalado
            _atuTexto.Text = $"O serviço instalado é a versão {servico} e esta janela é a {AppInfo.Version}. Atualize o serviço (o Linux vai pedir a sua senha).";
            _atuTexto.Foreground = Hud.B(Hud.Warn);
            Botao("Atualizar o serviço", async () =>
            {
                var err = await Conexao.Atual.InstallServiceAsync();
                if (err != null) Falha(err);
                else { _atuTexto.Text = "Serviço atualizado. A janela reconecta sozinha."; _atuBtn.IsVisible = false; Conexao.Atual.Restart(); }
            });
            return;
        }
        if (resp is not JsonElement u) { _atuTexto.Text = "Não consegui perguntar ao serviço se há versão nova."; return; }
        if (u.TryGetProperty("installed", out _))
        {
            // Janela nova do Windows: quem procura e instala é a Central (tela atual)
            _atuAutoLendo = true;
            _atuAuto.IsChecked = u.B("auto");
            _atuAutoLendo = false;
            _atuAutoCampo.IsVisible = true;
            _procurarBtn.IsVisible = false;
            _atuTexto.Text = u.B("installed")
                ? $"Versão {u.S("current")}. Para procurar agora, use a tela atual (Configurações › Instalação)."
                : $"Versão {u.S("current")}, rodando sem instalar: nada atualiza sozinho. Instale pela tela atual (Configurações › Instalação).";
            return;
        }
        string atual = u.S("atual") ?? AppInfo.Version, tipo = u.S("tipo") ?? "outro", pagina = u.S("pagina") ?? $"https://github.com/{Atualizacao.Repo}/releases/latest";
        string? nova = u.S("nova"), erro = u.S("erro");
        string quando = DateTime.TryParse(u.S("procurada"), out var q) ? $" Procurada às {q:HH:mm}." : "";
        if (u.B("instalando"))
        {
            _atuTexto.Text = "Instalando a versão nova… As ventoinhas ficam com a BIOS por alguns segundos e a janela reconecta sozinha.";
            return;
        }
        if (nova == null)
        {
            _atuTexto.Text = erro ?? $"Você está na versão mais nova ({atual}).{quando}";
            if (erro != null) _atuTexto.Foreground = Hud.B(Hud.Warn);
            return;
        }
        _atuTexto.Foreground = Hud.B(Hud.Sky);
        if (tipo == "deb")
        {
            _atuTexto.Text = $"A versão {nova} está disponível (você tem a {atual}). O serviço baixa, confere e instala sozinho; as ventoinhas ficam com a BIOS por alguns segundos.";
            Botao($"Atualizar para a {nova}", async () =>
            {
                var r = await Acao.Json(api => api.PostAsync<JsonElement>("/api/local/update/install"));
                if (r != null) { _atuTexto.Text = "Instalando… a janela reconecta sozinha quando o serviço voltar."; _atuBtn.IsVisible = false; }
            });
        }
        else if (Atualizacao.AppImage != null)
        {
            _atuTexto.Text = $"A versão {nova} está disponível (você tem a {atual}). A janela baixa o AppImage novo por cima deste e abre de novo.";
            Botao($"Baixar a {nova}", async () =>
            {
                _atuBarra.IsVisible = true;
                _atuBarra.Set(0);
                var err = await Atualizacao.BaixarAppImageAsync(nova, f => Avalonia.Threading.Dispatcher.UIThread.Post(() => _atuBarra.Set(f * 100)));
                _atuBarra.IsVisible = false;
                if (err != null) { Falha(err); return; }
                Atualizacao.Reabrir();
            });
        }
        else
        {
            _atuTexto.Text = $"A versão {nova} está disponível (você tem a {atual}). Baixe o .deb ou o AppImage na página de Releases.";
            Botao("Abrir a página", () => { Hud.Open(pagina); return Task.CompletedTask; });
        }
    }

    void Botao(string texto, Func<Task> acao)
    {
        ((TextBlock)((StackPanel)_atuBtn.Content!).Children[^1]).Text = texto;
        _atuAcao = acao;
        _atuBtn.IsVisible = true;
    }

    void Falha(string err)
    {
        _atuTexto.Text = err;
        _atuTexto.Foreground = Hud.B(Hud.Danger);
    }
}

/// <summary>Preferências só desta janela (tema e abrir ao entrar), em ~/.config/centraldopc.</summary>
public static class Prefs
{
    static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "centraldopc");
    static string TemaFile => Path.Combine(Dir, "tema");
    static string AutostartFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "autostart", "centraldopc.desktop");

    public static string Tema
    {
        get { try { return File.ReadAllText(TemaFile).Trim(); } catch { return "Escuro"; } }
        set { try { Directory.CreateDirectory(Dir); File.WriteAllText(TemaFile, value); } catch { } }
    }

    /// <summary>"Sistema": segue o GNOME/KDE (prefer-dark / prefer-light); sem resposta, escuro.</summary>
    public static bool Escuro(string tema)
    {
        if (tema == "Claro") return false;
        if (tema != "Sistema") return true;
        try
        {
            using var p = Process.Start(new ProcessStartInfo("gsettings", "get org.gnome.desktop.interface color-scheme") { RedirectStandardOutput = true, UseShellExecute = false });
            if (p == null) return true;
            string o = p.StandardOutput.ReadToEnd();
            p.WaitForExit(2000);
            return !o.Contains("prefer-light");
        }
        catch { return true; }
    }

    public static bool AbrirAoEntrar
    {
        get => File.Exists(AutostartFile);
        set
        {
            if (!value) { File.Delete(AutostartFile); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(AutostartFile)!);
            string exe = File.Exists("/usr/bin/centraldopc") ? "/usr/bin/centraldopc" : Environment.GetEnvironmentVariable("APPIMAGE") ?? Environment.ProcessPath ?? "centraldopc";
            File.WriteAllText(AutostartFile, "[Desktop Entry]\nType=Application\nName=Central do PC\nComment=Ventoinhas, temperaturas e o celular\n" +
                                             $"Exec=\"{exe}\"\nIcon=centraldopc\nTerminal=false\nX-GNOME-Autostart-enabled=true\n");
        }
    }
}
