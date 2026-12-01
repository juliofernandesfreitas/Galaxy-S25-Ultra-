using System.Net;
using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>
/// Backup das configurações do PC: guarda no celular (uma vez por dia sozinho), exporta um arquivo cifrado com
/// senha para o Google Drive e devolve para o PC (o mesmo depois de reinstalar, ou um PC novo).
/// </summary>
public sealed class BackupPage : LivePage
{
    readonly Switch _auto = NewSwitch(ConfigBackup.AutoEnabled, Ui.Good);
    readonly Button _now = Solid("Fazer backup agora", Ui.Good);
    readonly Button _open = Ui.Outline("Abrir arquivo (Google Drive…)");
    readonly VerticalStackLayout _list = new();
    readonly Label _pc = Ui.Sub("", 14);
    bool _busy;

    public BackupPage() : base("Backup", "Menu")
    {
        Body.Add(Ui.Card(new VerticalStackLayout
        {
            Children =
            {
                Ui.Caption("Configurações do PC"),
                Ui.Sub("Perfis, curvas, nomes das ventoinhas e sensores, energia, luzes, linha do tempo, clima e IA. Para trocar de PC ou reinstalar sem perder nada.", 14),
                _pc, _now,
                Line(),
                RowOf("Backup automático", "Uma vez por dia, quando algo muda. Fica no celular e o backup do Android leva para a sua conta Google.", _auto),
            }
        }, 14, Ui.Good));
        _now.Margin = new Thickness(0, 10, 0, 6);
        _now.Clicked += async (_, _) => await BackupNowAsync();
        _auto.Toggled += (_, e) => ConfigBackup.AutoEnabled = e.Value;

        Body.Add(Ui.Section("Backups no celular", Ui.Good));
        Body.Add(Ui.Card(_list, 14));
        _open.Margin = new Thickness(0, 12, 0, 0);
        _open.Clicked += async (_, _) => await OpenFileAsync();
        Body.Add(_open);
        Body.Add(new ContentView { HeightRequest = 8 });
        Body.Add(Ui.Sub("Para guardar no Google Drive: toque num backup → Salvar no Drive. O arquivo sai cifrado com a sua senha (as chaves da IA vão juntas). Para restaurar num PC novo: instale a Central do PC, pareie o celular e toque em Restaurar.", 12));
        Body.Add(new ContentView { HeightRequest = 6 });
        Body.Add(Ui.Sub("O pareamento dos celulares e a porta do PC não mudam ao restaurar. No Windows, as chaves da IA só funcionam na mesma conta do Windows; em outro PC, digite-as de novo.", 12));
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        RenderList();
    }

    protected override void Render(StatusDto s)
    {
        _pc.Text = $"Conectado: {ConnectionStore.Title}";
        _now.IsEnabled = !_busy;
    }

    async Task BackupNowAsync()
    {
        if (_busy || Api is not { } api) { await Ui.Toast("Conecte no PC primeiro."); return; }
        _busy = true; _now.IsEnabled = false; _now.Text = "BUSCANDO NO PC…";
        try
        {
            var b = await ConfigBackup.SaveFromPcAsync(api);
            RenderList();
            Ui.Snack(b != null ? $"Backup guardado: {b.Profiles} perfis." : "Backup guardado.");
        }
        catch (ApiException e) when (e.Status == HttpStatusCode.NotFound)
        {
            await Ui.Toast("Atualize a Central do PC (3.23 ou mais nova) para fazer backup pelo celular.");
        }
        catch (Exception ex) { await Ui.Toast("Não deu para fazer o backup: " + Friendly(ex)); }
        finally { _busy = false; _now.IsEnabled = true; _now.Text = "FAZER BACKUP AGORA"; }
    }

    void RenderList()
    {
        _list.Clear();
        var all = ConfigBackup.List();
        if (all.Count == 0)
        {
            _list.Add(Ui.Sub("Nenhum backup ainda. Toque em Fazer backup agora (com o PC conectado).", 14));
            return;
        }
        var br = new System.Globalization.CultureInfo("pt-BR");
        for (int i = 0; i < Math.Min(all.Count, 20); i++)
        {
            var b = all[i];
            if (i > 0) _list.Add(Line());
            bool here = b.PcId == ConnectionStore.CurrentId;
            var row = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, Padding = new Thickness(0, 6) };
            row.Add(new VerticalStackLayout
            {
                Children =
                {
                    Ui.Bold(b.CreatedAt.ToString("dd/MM/yyyy · HH:mm", br), 17),
                    Ui.Sub($"{b.PcName}{(b.Os != null ? " · " + b.Os : "")} · {b.Profiles} perfis{(b.Version != null ? " · v" + b.Version : "")}", 13),
                }
            }, 0, 0);
            if (here) row.Add(Badge("Este PC", Ui.Good), 1, 0);
            var tap = new TapGestureRecognizer();
            tap.Tapped += async (_, _) => await ActAsync(b);
            row.GestureRecognizers.Add(tap);
            _list.Add(row);
        }
    }

    async Task ActAsync(BackupItem b)
    {
        string pc = ConnectionStore.Title;
        var pick = await DisplayActionSheetAsync($"Backup de {b.CreatedAt:dd/MM HH:mm}", "Cancelar", "Apagar",
            $"Restaurar em {pc}", "Salvar no Drive (arquivo cifrado)");
        if (pick == null || pick == "Cancelar") return;
        if (pick == "Apagar")
        {
            if (await DisplayAlertAsync("Apagar este backup?", "Só some do celular. O PC não muda.", "Apagar", "Cancelar")) { ConfigBackup.Delete(b); RenderList(); }
        }
        else if (pick.StartsWith("Restaurar")) await RestoreAsync(b);
        else await ExportAsync(b);
    }

    async Task RestoreAsync(BackupItem b)
    {
        if (Api is not { } api) { await Ui.Toast("Conecte no PC primeiro."); return; }
        string other = b.PcId != ConnectionStore.CurrentId ? $"\n\nEsse backup é de {b.PcName}{(b.Os != null ? " (" + b.Os + ")" : "")}. Nomes de ventoinhas e sensores de outro PC podem não bater." : "";
        if (!await DisplayAlertAsync($"Restaurar em {ConnectionStore.Title}?",
                $"Troca todos os perfis, curvas e ajustes do PC pelos do backup de {b.CreatedAt:dd/MM HH:mm}. A Central do PC fecha e abre de novo (as ventoinhas ficam com a BIOS por alguns segundos).{other}",
                "Restaurar", "Cancelar")) return;
        try
        {
            // Guarda como está agora, para dar para voltar atrás
            try { await ConfigBackup.SaveFromPcAsync(api, onlyIfChanged: true); } catch { }
            var r = await ConfigBackup.RestoreAsync(api, b);
            RenderList();
            await Ui.Toast(r.Message ?? "Backup enviado. O PC vai reabrir com ele.");
        }
        catch (ApiException e) when (e.Status == HttpStatusCode.NotFound)
        {
            await Ui.Toast("Atualize a Central do PC (3.23 ou mais nova) para restaurar pelo celular.");
        }
        catch (Exception ex) { await Ui.Toast("Não deu para restaurar: " + Friendly(ex)); }
    }

    async Task ExportAsync(BackupItem b)
    {
        var pw = await DisplayPromptAsync("Senha do arquivo", "O arquivo sai cifrado. Sem essa senha ninguém abre (nem você): guarde-a bem.",
            "Continuar", "Cancelar", "senha (mínimo 4)", 64, Keyboard.Text);
        if (pw == null) return;
        if (pw.Length < 4) { await Ui.Toast("Use uma senha com pelo menos 4 letras ou números."); return; }
        var again = await DisplayPromptAsync("Repita a senha", null, "Salvar", "Cancelar", null, 64, Keyboard.Text);
        if (again == null) return;
        if (again != pw) { await Ui.Toast("As senhas não são iguais."); return; }
        try
        {
            string file = await Task.Run(() => ConfigBackup.Export(b, pw));
            // A folha de compartilhar do Android tem "Salvar no Drive" (e e-mail, WhatsApp, arquivos...)
            await Share.RequestAsync(new ShareFileRequest
            {
                Title = "Salvar o backup da Central do PC",
                File = new ShareFile(file, "application/octet-stream"),
            });
        }
        catch (Exception ex) { await Ui.Toast("Não deu para criar o arquivo: " + ex.Message); }
    }

    async Task OpenFileAsync()
    {
        try
        {
            var f = await FilePicker.PickAsync(new PickOptions { PickerTitle = "Escolha o backup da Central do PC" });
            if (f == null) return;
            string text;
            using (var s = await f.OpenReadAsync())
            using (var r = new StreamReader(s))
            {
                if (s.CanSeek && s.Length > 8 * 1024 * 1024) { await Ui.Toast("Esse arquivo é grande demais para ser um backup."); return; }
                text = await r.ReadToEndAsync();
            }
            string? pw = null;
            if (ConfigBackup.IsEncrypted(text))
            {
                pw = await DisplayPromptAsync("Senha do backup", "A senha que você escolheu ao salvar o arquivo.", "Abrir", "Cancelar", null, 64, Keyboard.Text);
                if (pw == null) return;
            }
            var b = await Task.Run(() => ConfigBackup.Import(text, pw));
            RenderList();
            if (await DisplayAlertAsync("Backup aberto", $"{b.PcName} · {b.CreatedAt:dd/MM/yyyy HH:mm} · {b.Profiles} perfis. Restaurar agora em {ConnectionStore.Title}?", "Restaurar", "Depois"))
                await RestoreAsync(b);
        }
        catch (Exception ex) { await Ui.Toast(ex is InvalidOperationException ? ex.Message : "Não deu para abrir o arquivo: " + ex.Message); }
    }
}
