using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace ControleVentoinhas;

// =====================================================================================
//  Rotas dos relatórios de erro (3.22): o celular e o relógio mandam os erros deles para o PC,
//  que limpa os dados pessoais e envia para o GitHub com a chave. A janela do Linux usa as
//  mesmas rotas. Contrato em docs/API-celular.md.
// =====================================================================================

public sealed partial class RemoteServer
{
    int _errorPosts;
    DateTime _errorHour;

    void MapErrorApi(WebApplication app)
    {
        app.MapGet("/api/errors", () => Api(async () => Ok(await OnUi(ErrorsJson))));
        app.MapGet("/api/errors/{id}", (string id) => Api(() =>
        {
            var r = ErrorReports.Find(id) ?? throw NotFound("Relatório não encontrado.");
            return Task.FromResult(Ok(new { id = r.Id, title = ErrorReports.IssueTitle(r), body = ErrorReports.IssueBody(r), browserUrl = ErrorReports.BrowserUrl(r) }));
        }));
        // {"kind":"fechou|erro|dados|manual","source":"celular|relogio","title","detail","signature","version","device"}
        app.MapPost("/api/errors", (HttpRequest req) => Api(async () =>
        {
            var b = await Body(req);
            if (DateTime.Now - _errorHour > TimeSpan.FromHours(1)) { _errorHour = DateTime.Now; _errorPosts = 0; }
            if (++_errorPosts > 30) throw new ApiException(429, "Muitos relatórios nesta hora.");
            string title = StrOf(b, "title")?.Trim() ?? "";
            string detail = StrOf(b, "detail") ?? "";
            if (title.Length == 0 && detail.Length == 0) throw Bad("Falta \"title\" ou \"detail\".");
            if (detail.Length > 40000) detail = detail[..40000];
            var r = ErrorReports.Add(StrOf(b, "source") ?? "celular", StrOf(b, "kind") ?? "erro",
                title.Length > 0 ? title : detail.Split('\n')[0], detail, StrOf(b, "signature"), StrOf(b, "version"), StrOf(b, "device"));
            return Ok(new { id = r.Id, state = r.State, stateText = ErrorReports.StateName(r) });
        }));
        // {"enabled":true,"watchData":true,"token":"github_pat_..." ("" apaga)}
        app.MapPost("/api/errors/settings", (HttpRequest req) => Api(async () =>
        {
            var b = await Body(req);
            bool? on = Bool(b, "enabled"), watch = Bool(b, "watchData");
            bool hasToken = Has(b, "token", out var tv);
            string? token = hasToken ? Str(tv) : null;
            if (token is { Length: > 0 } && (token.Length < 20 || token.Length > 300 || token.Any(char.IsWhiteSpace)))
                throw Bad("Essa chave não parece uma chave do GitHub.");
            return Ok(await OnUi(() =>
            {
                var p = _cfg.ErrorReports;
                if (on != null) p.Enabled = on.Value;
                if (watch != null) p.WatchData = watch.Value;
                _save();
                if (hasToken) ErrorReports.SetToken(token);
                else if (on == true) ErrorReports.RetryNow();
                ErrorReports.NotifySettings();
                return ErrorsJson();
            }));
        }));
        app.MapPost("/api/errors/send", () => Api(async () =>
        {
            ErrorReports.RetryNow();
            await ErrorReports.SendPendingAsync();
            return Ok(await OnUi(ErrorsJson));
        }));
        app.MapPost("/api/errors/{id}/browser", (string id) => Api(() =>
        {
            ErrorReports.MarkBrowser(id);
            return Task.FromResult(Ok(new { ok = true }));
        }));
        app.MapDelete("/api/errors/{id}", (string id) => Api(async () => { ErrorReports.Remove(id); return Ok(await OnUi(ErrorsJson)); }));
        app.MapDelete("/api/errors", () => Api(async () => { ErrorReports.Clear(); return Ok(await OnUi(ErrorsJson)); }));
    }

    object ErrorsJson()
    {
        var p = _cfg.ErrorReports;
        return new
        {
            p.Enabled, p.WatchData, tokenSet = ErrorReports.HasToken, source = ErrorReports.ThisSource,
            sentToday = ErrorReports.SentToday, lastError = ErrorReports.LastSendError,
            tokenHelp = ErrorReports.TokenHelpUrl, repo = ErrorReports.Repo,
            reports = ErrorReports.Snapshot().Take(30).Select(r => new
            {
                r.Id, r.Kind, r.Source, sourceText = ErrorReports.SourceName(r.Source), r.Title, r.Version, r.At, r.LastAt, r.Count,
                r.State, stateText = ErrorReports.StateName(r), r.Issue, r.IssueUrl, r.Error,
            }),
        };
    }
}
