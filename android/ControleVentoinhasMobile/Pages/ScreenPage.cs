
using System.Net;
using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>
/// A tela do PC vista no celular: uma foto na hora, ou "ao vivo" (até 2 por segundo, só com a tela aberta).
/// Pinça para ampliar, arrasta para mover, toque duplo volta ao tamanho normal. Deitado, ocupa a tela toda.
/// </summary>
public sealed class ScreenPage : LivePage
{
    static readonly (string Name, int Width, int Quality)[] Qualities = { ("Leve", 960, 55), ("Normal", 1600, 70), ("Nítida", 2560, 85) };

    readonly Image _img = new() { Aspect = Aspect.AspectFit, BackgroundColor = Colors.Black };
    readonly Grid _frame = new() { BackgroundColor = Colors.Black, HeightRequest = 240, IsClippedToBounds = true };
    readonly Label _empty = new() { Text = "Toque em Atualizar para ver a tela do PC", TextColor = Ui.SubText, FontFamily = Ui.FontBody, FontSize = 14, HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center, HorizontalTextAlignment = TextAlignment.Center, Margin = new Thickness(20) };
    readonly ActivityIndicator _spin = new() { Color = Ui.Accent, WidthRequest = 28, HeightRequest = 28, HorizontalOptions = LayoutOptions.End, VerticalOptions = LayoutOptions.Start, Margin = new Thickness(10) };
    readonly Button _refresh = Solid("⟳  Atualizar", Ui.Accent);
    readonly Button _save = Ui.Outline("Salvar foto");
    readonly Switch _live = NewSwitch(false, Ui.Accent);
    readonly Label _info = Ui.Sub("", 13);
    readonly HorizontalStackLayout _qualityChips = new(), _screenChips = new();
    readonly Dictionary<int, Button> _qChips = new();
    readonly View _controls;
    int _quality = 1, _screen = -1, _gen;
    byte[]? _last;
    string _mime = "image/jpeg";
    bool _busy, _oldServer, _infoLoaded;
    double _scale = 1, _startScale = 1, _x, _y, _startX, _startY;

    protected override bool ImmersiveLandscape => true;

    public ScreenPage() : base("Tela do PC", "Menu")
    {
        _frame.Add(_empty);
        _frame.Add(_img);
        _frame.Add(_spin);
        var pinch = new PinchGestureRecognizer();
        pinch.PinchUpdated += OnPinch;
        var pan = new PanGestureRecognizer { TouchPoints = 1 };
        pan.PanUpdated += OnPan;
        var dbl = new TapGestureRecognizer { NumberOfTapsRequired = 2 };
        dbl.Tapped += (_, _) => ResetZoom();
        _frame.GestureRecognizers.Add(pinch);
        _frame.GestureRecognizers.Add(pan);
        _frame.GestureRecognizers.Add(dbl);
        Body.Add(new Border { Content = _frame, Stroke = Ui.HudBorder, StrokeThickness = 1, Margin = new Thickness(0, 0, 0, 6) });
        Body.Add(_info);

        for (int i = 0; i < Qualities.Length; i++)
        {
            int q = i;
            var chip = Ui.Chip(Qualities[i].Name, i == _quality);
            chip.Clicked += (_, _) => { _quality = q; foreach (var (k, b) in _qChips) Ui.StyleChip(b, k == q); _ = ShootAsync(); };
            _qChips[i] = chip;
            _qualityChips.Add(chip);
        }
        _refresh.Clicked += async (_, _) => await ShootAsync();
        _save.Clicked += async (_, _) => await SaveAsync();
        _live.Toggled += (_, e) => { if (e.Value) StartLive(); };
        var buttons = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 10, Margin = new Thickness(0, 10, 0, 0) };
        buttons.Add(_refresh, 0, 0);
        buttons.Add(_save, 1, 0);
        _controls = new VerticalStackLayout
        {
            Children =
            {
                buttons,
                new ContentView { Margin = new Thickness(0, 12, 0, 8), Content = Ui.Card(new VerticalStackLayout
                {
                    Children =
                    {
                        RowOf("Ao vivo", "Fotos seguidas (até 2 por segundo) enquanto esta tela estiver aberta", _live),
                        Line(),
                        Ui.Caption("Qualidade"), _qualityChips, _screenChips,
                    }
                }, 14, Ui.Accent) },
                Ui.Sub("Pinça para ampliar, arraste para mover e toque duas vezes para voltar. Deite o celular para ver em tela cheia. Jogo em tela cheia exclusiva pode aparecer preto (o Windows não deixa copiar).", 12),
            }
        };
        Body.Add(_controls);
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (_last == null) _ = ShootAsync();
        if (_live.IsToggled) StartLive();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _gen++;   // para o ao vivo
    }

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        if (width > 0 && height > 0 && width <= height) _frame.HeightRequest = Math.Max(200, (width - 32) * 9 / 16);
    }

    protected override void OnLandscape(bool landscape, double height)
    {
        _controls.IsVisible = _info.IsVisible = !landscape;
        _frame.HeightRequest = landscape ? height : Math.Max(200, (Width - 32) * 9 / 16);
        Body.Padding = landscape ? new Thickness(0) : new Thickness(16, 0, 16, 24);
        ResetZoom();
    }

    void StartLive()
    {
        int gen = ++_gen;
        Dispatcher.StartTimer(TimeSpan.FromMilliseconds(500), () =>
        {
            if (gen != _gen || !_live.IsToggled) return false;
            if (!_busy) _ = ShootAsync();
            return true;
        });
    }

    async Task LoadScreensAsync(ApiClient api)
    {
        _infoLoaded = true;
        try
        {
            var info = await api.GetAsync<ScreensDto>("/api/screen/info");
            _screenChips.Clear();
            if (info.Screens.Count <= 1) return;
            var chips = new List<Button>();
            foreach (var s in info.Screens)
            {
                var chip = Ui.Chip(s.Primary ? $"Monitor {s.Index + 1} ★" : $"Monitor {s.Index + 1}", s.Primary);
                int idx = s.Index;
                chip.Clicked += (_, _) => { _screen = idx; for (int i = 0; i < chips.Count; i++) Ui.StyleChip(chips[i], chips[i] == chip); _ = ShootAsync(); };
                chips.Add(chip);
                _screenChips.Add(chip);
            }
        }
        catch { }
    }

    async Task ShootAsync()
    {
        if (_busy || _oldServer || Api is not { } api) return;
        _busy = true;
        _spin.IsRunning = true;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            if (!_infoLoaded) _ = LoadScreensAsync(api);
            var (_, w, q) = Qualities[_quality];
            var bytes = await api.GetBytesAsync($"/api/screen?w={w}&q={q}&screen={_screen}");
            _last = bytes;
            _mime = bytes.Length > 2 && bytes[0] == 0xFF && bytes[1] == 0xD8 ? "image/jpeg" : "image/png";
            _img.Source = ImageSource.FromStream(() => new MemoryStream(bytes));
            _empty.IsVisible = false;
            _info.Text = $"{DateTime.Now:HH:mm:ss} · {bytes.Length / 1024} KB · {sw.ElapsedMilliseconds} ms";
            SetNotice(null);
        }
        catch (ApiException e) when (e.Status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
        {
            _oldServer = true;
            _live.IsToggled = false;
            SetNotice("Para ver a tela do PC no celular, atualize a Central do PC (3.21 ou mais nova).");
        }
        catch (ApiException e) when (e.Status is HttpStatusCode.NotImplemented)
        {
            _live.IsToggled = false;
            _empty.IsVisible = _last == null;
            SetNotice(e.Message);
        }
        catch (Exception ex)
        {
            if (!_live.IsToggled) SetNotice(Friendly(ex));
        }
        finally
        {
            _busy = false;
            _spin.IsRunning = false;
        }
    }

    async Task SaveAsync()
    {
        if (_last == null) { await Ui.Toast("Tire uma foto da tela primeiro (Atualizar)."); return; }
        try
        {
            string ext = _mime == "image/png" ? ".png" : ".jpg";
            string file = Path.Combine(FileSystem.CacheDirectory, $"Tela-do-PC-{DateTime.Now:yyyy-MM-dd_HH-mm-ss}{ext}");
            await File.WriteAllBytesAsync(file, _last);
            await Share.RequestAsync(new ShareFileRequest { Title = "Foto da tela do PC", File = new ShareFile(file, _mime) });
        }
        catch (Exception ex) { await Ui.Toast("Não deu para salvar: " + ex.Message); }
    }

    // ---------- Zoom ----------

    void OnPinch(object? sender, PinchGestureUpdatedEventArgs e)
    {
        if (e.Status == GestureStatus.Started) _startScale = _scale;
        else if (e.Status == GestureStatus.Running)
        {
            _scale = Math.Clamp(_scale * e.Scale, 1, 6);
            Apply();
        }
    }

    void OnPan(object? sender, PanUpdatedEventArgs e)
    {
        if (_scale <= 1.01) return;
        if (e.StatusType == GestureStatus.Started) { _startX = _x; _startY = _y; }
        else if (e.StatusType == GestureStatus.Running)
        {
            _x = _startX + e.TotalX;
            _y = _startY + e.TotalY;
            Apply();
        }
    }

    void Apply()
    {
        double maxX = _frame.Width * (_scale - 1) / 2, maxY = _frame.Height * (_scale - 1) / 2;
        _x = Math.Clamp(_x, -maxX, maxX);
        _y = Math.Clamp(_y, -maxY, maxY);
        _img.Scale = _scale;
        _img.TranslationX = _x;
        _img.TranslationY = _y;
    }

    void ResetZoom()
    {
        _scale = 1; _x = _y = 0;
        Apply();
    }
}
