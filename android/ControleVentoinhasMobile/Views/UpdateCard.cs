using ControleVentoinhasMobile.Services;

namespace ControleVentoinhasMobile.Views;

/// <summary>
/// Cartão de atualização do app: aparece sozinho quando existe versão nova (na nuvem ou no PC),
/// mostra o download e o botão Atualizar. Some quando não há nada.
/// </summary>
public sealed class UpdateCard : ContentView
{
    readonly Label _caption = Ui.Caption("Atualização do app", Ui.Teal);
    readonly Label _title = Ui.Bold("", 19);
    readonly Label _status = Ui.Sub("", 14);
    readonly Label _notes = new() { FontFamily = Ui.FontBody, FontSize = 13, TextColor = Ui.Text, MaxLines = 4, LineBreakMode = LineBreakMode.TailTruncation, Margin = new Thickness(0, 6, 0, 0) };
    readonly ProgressBar _bar = Ui.Meter(Ui.Teal);
    readonly Button _go;
    readonly View _update;
    readonly View _done;
    readonly Label _doneText = Ui.Sub("", 14);

    public UpdateCard()
    {
        Margin = new Thickness(0, 0, 0, 8);
        IsVisible = false;
        _go = new Button
        {
            FontFamily = Ui.FontHudBold, CharacterSpacing = 2, CornerRadius = 4, HeightRequest = 50,
            BackgroundColor = Ui.Teal, TextColor = Ui.OnAccent, Margin = new Thickness(0, 10, 0, 0),
        };
        _go.Clicked += async (_, _) =>
        {
            try { await AppUpdater.UpdateNowAsync(); }
            catch { } // a mensagem já fica em AppUpdater.Error
            Refresh();
        };
        _update = Ui.Card(new VerticalStackLayout { Children = { _caption, _title, _status, _notes, _bar, _go } }, 14, Ui.Teal);

        var doneBox = new VerticalStackLayout { Children = { Ui.Caption("App atualizado", Ui.Good), Ui.Bold($"Versão {AppInfo.Current.VersionString} instalada", 17), _doneText } };
        _doneText.Text = "Pareamento e ajustes continuam iguais. Toque para fechar este aviso.";
        _done = Ui.Card(doneBox, 12, Ui.Good);
        _done.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(AppUpdater.DismissJustUpdated) });

        Loaded += (_, _) =>
        {
            AppUpdater.Changed += OnChanged;
            Refresh();
            _ = AppUpdater.AutoAsync();
        };
        Unloaded += (_, _) => AppUpdater.Changed -= OnChanged;
    }

    void OnChanged() => MainThread.BeginInvokeOnMainThread(Refresh);

    void Refresh()
    {
        var u = AppUpdater.Available;
        if (u == null)
        {
            bool showDone = AppUpdater.JustUpdatedTo != null;
            Content = showDone ? _done : null;
            IsVisible = showDone;
            return;
        }

        Content = _update;
        IsVisible = true;
        string version = u.VersionName ?? "nova";
        string where = u.FromCloud ? "na nuvem" : "no PC";
        string mb = u.Size > 0 ? $"{u.Size / 1024f / 1024f:0.0} MB" : "";
        string mine = $"Você está na {AppInfo.Current.VersionString}.";
        bool ready = AppUpdater.Progress == null && AppUpdater.IsReady(u);

        _caption.Text = u.FromCloud ? "ATUALIZAÇÃO DO APP · NUVEM" : "ATUALIZAÇÃO DO APP · PC";
        _bar.IsVisible = AppUpdater.Progress != null;
        _bar.Progress = AppUpdater.Progress ?? 0;
        _notes.Text = u.Notes;
        _notes.IsVisible = !string.IsNullOrEmpty(u.Notes);
        _go.IsEnabled = AppUpdater.Progress == null && !AppUpdater.Installing;

        if (AppUpdater.Installing)
        {
            _title.Text = $"Instalando a {version}…";
            _status.Text = "Se o Android pedir, toque em Atualizar. O app fecha durante a instalação; abra de novo em seguida. Pareamento e ajustes continuam.";
            _go.Text = "INSTALANDO…";
        }
        else if (AppUpdater.Progress is { } p)
        {
            _title.Text = $"Baixando a versão {version}";
            _status.Text = $"Baixando {where}… {p * 100:0}%{(mb != "" ? $" de {mb}" : "")}";
            _go.Text = $"BAIXANDO… {p * 100:0}%";
        }
        else if (ready)
        {
            _title.Text = $"Versão {version} pronta";
            _status.Text = (AppUpdater.Auto
                ? "Já está baixada. Ela instala sozinha quando você sair do app, ou toque em Atualizar agora. "
                : "Já está baixada. ") + mine;
            _go.Text = "⬆  ATUALIZAR AGORA";
        }
        else
        {
            _title.Text = $"Versão {version} disponível";
            _status.Text = $"Encontrada {where}{(mb != "" ? $" ({mb})" : "")}. {mine}" +
                           (AppUpdater.Auto && u.FromCloud ? " No Wi‑Fi ela é baixada sozinha." : "");
            _go.Text = "⬇  BAIXAR E ATUALIZAR";
        }

        if (AppUpdater.Error is { } err && !AppUpdater.Installing && AppUpdater.Progress == null)
        {
            _status.Text = err;
            _status.TextColor = Ui.Danger;
        }
        else _status.TextColor = Ui.SubText;
    }
}
