using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace ControleVentoinhas;

// =====================================================================================
//  Gerenciador de processos pelo celular (3.15.0): ver o que pesa no PC e fechar um
//  programa de longe (o app sempre pede confirmação antes). Contrato em docs/API-celular.md.
// =====================================================================================

public sealed partial class RemoteServer
{
    void MapProcessApi(WebApplication app)
    {
        app.MapGet("/api/processes", () => Api(async () => Ok(await Task.Run(ProcessesJson))));

        app.MapPost("/api/processes/close", (HttpRequest req) => Api(async () =>
        {
            var b = await Body(req);
            string key = (StrOf(b, "key") ?? throw Bad("Mande o programa: {\"key\":\"chrome\",\"force\":false}.")).Trim().ToLowerInvariant();
            bool force = Bool(b, "force") ?? false;
            return await Task.Run(() =>
            {
                var w = ProcessWatch.Instance;
                var g = w.Groups().FirstOrDefault(x => x.Key == key)
                    ?? throw NotFound("Esse programa não está mais aberto no PC.");
                if (g.Protect != null) throw Conflict($"{g.Name} não pode ser fechado pelo celular. {g.Protect}");
                var (asked, remaining, error) = w.Close(g, force);
                if (error != null) throw Conflict(error);
                Audit(req.HttpContext, (force ? "Programa fechado à força: " : "Programa fechado: ") + g.Name, null, force ? 1 : 0);
                string msg = remaining == 0 ? $"{g.Name} foi fechado."
                    : force ? $"{g.Name}: {remaining} de {g.Count} processos ainda não fecharam."
                    : $"Pedi para {g.Name} fechar. Se ele perguntar se quer salvar, responda no PC (ou use Forçar).";
                return Ok(new { key = g.Key, name = g.Name, force, asked, remaining, closed = remaining == 0, message = msg });
            });
        }));
    }

    static object ProcessesJson()
    {
        var groups = ProcessWatch.Instance.Groups();
        return new
        {
            os = OsFamily,
            cores = Environment.ProcessorCount,
            ramTotalMb = SystemInfo.TotalRamGb() is int gb ? gb * 1024 : (int?)null,
            ramPercent = SystemInfo.RamLoad() is float r ? MathF.Round(r, 1) : (float?)null,
            cpu = Math.Round(Math.Min(100, groups.Sum(g => g.Cpu)), 1),
            ramUsedMb = groups.Sum(g => g.RamBytes) / 1048576,
            count = groups.Sum(g => g.Count),
            groups = groups.Where(g => g.RamBytes >= 1048576 || g.Cpu >= 0.1).Select(g => new
            {
                key = g.Key,
                name = g.Name,
                exe = g.Exe,
                title = g.Title,
                kind = g.Protect != null ? "system" : g.Window ? "app" : "background",
                count = g.Count,
                cpu = Math.Round(g.Cpu, 1),
                ramMb = Math.Round(g.RamBytes / 1048576.0, 1),
                diskKBps = Math.Round(g.DiskBps / 1024.0, 1),
                path = g.Path,
                canClose = g.Protect == null,
                protect = g.Protect,
            }),
        };
    }
}
