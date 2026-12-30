using ControleVentoinhas;
using System.IO.Compression;
using System.Security.Principal;

namespace CentralTests;

static class Smoke
{
    static int count;

    static void Check(bool ok, string test)
    {
        if (!ok) throw new Exception("Falhou " + test);
        Console.WriteLine($"OK {++count} - {test}");
    }

    static bool Throws<T>(Action action) where T : Exception
    {
        try { action(); return false; }
        catch (T) { return true; }
    }

    [STAThread]
    static int Main(string[] args)
    {
        var root = Directory.CreateTempSubdirectory("CentralPC-sandbox-");
        try
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string logs = Path.Combine(root.FullName, "logs");
            StartupLog.Open(logs);
            if (args is ["--janela", var janela, var saida])
            {
                AppConfig.FolderOverride = Path.Combine(root.FullName, "config");
                JanelaNova.Run(Path.GetFullPath(janela), Path.GetFullPath(saida));
                return 0;
            }
            TestPreLogin();
            AppConfig.FolderOverride = Path.Combine(root.FullName, "config");
            var fresh = Program.LoadConfig();
            Check(fresh.Profiles.Count >= 4 && !File.Exists(AppConfig.FilePath), "configuração nova sem gravação");
            Check(Recovery.RunProbe("gabinete") == 0, "Gabinete 3D desenhado antes de Shown");
            Check(Recovery.RunProbe("diagnostico") == 0, "construtor DiagnosticoForm sem coleta");
            LocalRoutes.Run();
            Check(true, "rotas /api/local só com a chave local");
            using (var hw = HardwareService.Offline(fresh))
            {
                Check(!hw.Fans.Any() && hw.Latest.Cpu == null && hw.Latest.Gpu == null, "sem hardware");
                Check(Throws<InvalidOperationException>(() => hw.Start(ControlPlan.From(fresh, hw))), "controle bloqueado na simulação");
                var sensor = System.Reflection.DispatchProxy.Create<LibreHardwareMonitor.Hardware.ISensor, NoAccess>();
                var channel = new FanChannel { Info = new FanInfo(), Index = 0, Id = "teste", ControlSensor = sensor, CalibrationRequested = true };
                var plan = ControlPlan.From(fresh, hw);
                hw.Fans.Add(channel);
                var missing = false;
                hw.Updated += snap => missing = snap.ControlFault && snap.Paused && snap.Fans.Single().Alert && snap.Cpu == null;
                hw.PublishFault(plan);
                Check(missing && !channel.CalibrationRequested, "alerta de falha, cancelamento de calibração e nenhum acesso físico");
                hw.Fans.Clear();
                using var page = new GabinetePage(fresh, hw, new History(), () => { });
                for (int i = 0; i < 50; i++) page.Size = new Size(i % 2 == 0 ? 780 : 1650, 600 + i);
                var cards = page.Controls.Cast<Control>().Where(c => c is Card).ToArray();
                Check(cards.Length == 7 && cards.All(c => c.Width > 0 && c.Height > 0) &&
                    cards.All(c => !cards.Any(o => o != c && c.Bounds.IntersectsWith(o.Bounds))), "50 redimensionamentos e 7 cartões sem sobreposição");
            }

            Check(!HardwareService.ValidThermals(null, 40, true) && !HardwareService.ValidThermals(float.NaN, 45, true) &&
                !HardwareService.ValidThermals(40, float.PositiveInfinity, true) && !HardwareService.ValidThermals(40, null, true)
                && HardwareService.ValidThermals(40, null, false) && HardwareService.ValidThermals(70, 50, true), "validação térmica com sensores ausentes ou inválidos");
            Check(Recovery.RunProbe("invalido") == 2, "módulo desconhecido rejeitado");
            Check(Recovery.Preview(fresh, false), "MainForm nova, Shown e saída sem hardware");
            Rolagem.Run(fresh);
            Check(true, "Configurações rola até o fim");
            Directory.CreateDirectory(AppConfig.Folder);
            File.WriteAllText(AppConfig.FilePath, """{"ActiveProfile":"Anterior","Profiles":[{"Name":"Anterior","Fans":{}}],"IntervalMs":1000,"RemoteEnabled":true,"Rgb":{"Enabled":true}}""");
            var old = Program.LoadConfig();
            Check(old.ActiveProfile == "Anterior" && old.Profiles.Count >= 5, "perfil antigo preservado");
            Check(Recovery.Preview(old, true), "MainForm minimizada sem Shown com perfil antigo e opcionais inibidos");
            File.WriteAllText(AppConfig.FilePath, "{");
            Check(Throws<System.Text.Json.JsonException>(() => Program.LoadConfig()) && File.ReadAllText(AppConfig.FilePath) == "{", "JSON incompleto preservado");
            StartupLog.Begin();
            StartupLog.Mark("GabinetePage");
            StartupLog.Inspect();
            StartupLog.Begin();
            StartupLog.Mark("MainForm");
            StartupLog.Inspect();
            Check(StartupLog.Failures == 2 && StartupLog.Previous == "MainForm", "duas interrupções e última etapa");
            using (var safe = new RecoveryForm { Opacity = 0, ShowInTaskbar = false })
            {
                bool opened = false;
                safe.Shown += (_, _) => { opened = true; safe.BeginInvoke(safe.Close); };
                Application.Run(safe);
                Check(opened && File.ReadAllText(AppConfig.FilePath) == "{", "modo seguro com configuração inválida");
            }
            StartupLog.Complete();
            StartupLog.Inspect();
            Check(StartupLog.Failures == 0, "fim normal limpa contador");
            Check(Throws<IOException>(() => StartupLog.Run("teste.erro", () => throw new IOException(@"token=PRIVADO C:\Users\Privado\segredo"))), "exceção controlada");
            string output = Path.Combine(root.FullName, "relatorio.zip");
            StartupLog.Export(output);
            using (var zip = ZipFile.OpenRead(output))
            {
                string text = string.Join("\n", zip.Entries.Select(entry => { using var r = new StreamReader(entry.Open()); return r.ReadToEnd(); }));
                Check(zip.Entries.All(e => e.Name.EndsWith(".log") || e.Name == "resumo.txt") && text.Contains("System.IO.IOException") &&
                    text.Contains("Smoke") && !text.Contains("PRIVADO") && !text.Contains(@"C:\Users") && !text.Contains("segredo"), "relatório técnico com pilha sem segredos");
            }
            for (int i = 0; i < 15; i++) StartupLog.Write(new string('a', 300000));
            var files = new DirectoryInfo(logs).GetFiles("inicio-*.log");
            Check(files.Length == 12 && files.All(f => f.Length <= 512 * 1024), "rotação de arquivos");
            string? release = null;
            foreach (var path in args)
            {
                if (Directory.Exists(path))
                {
                    if (release == null) { TestPackage(path, root.FullName); release = path; }
                    else TestLegacy(release, path, root.FullName);
                    continue;
                }
                string original = File.ReadAllText(path);
                var local = AppConfig.ParseStartup(original);
                local.EnsureDefaults();
                using var hw = HardwareService.Offline(local);
                using var page = new GabinetePage(local, hw, new History(), () => { });
                page.Size = new Size(1360, 860);
                Check(local.Profiles.Count > 0 && File.ReadAllText(path) == original, "configuração local real em memória e Gabinete, arquivo intacto");
            }
            Console.WriteLine($"TOTAL {count}");
            return 0;
        }
        catch (Exception ex)
        {
            foreach (var log in Directory.GetFiles(StartupLog.Folder, "*.log"))
                foreach (var line in File.ReadLines(log).Where(l => l.Contains("PREVIEW") || l.Contains("HandleCreated") || l.Contains("Shown") || l.Contains("pronto.")))
                    Console.WriteLine(line);
            Console.Error.WriteLine(ex.GetType().Name + "\n" + ex.StackTrace);
            for (var inner = ex.InnerException; inner != null; inner = inner.InnerException)
                Console.Error.WriteLine(inner.GetType().Name + "\n" + inner.StackTrace);
            return 1;
        }
        finally
        {
            try { root.Delete(true); } catch (IOException) { }
        }
    }

    static void TestPreLogin()
    {
        string id = @"Local\CentralTeste-" + Guid.NewGuid().ToString("N");
        string signal = id + "-sair";
        using var host = PreLogin.OpenInstance(out bool first, id);
        Check(first && !PreLogin.AskHostToQuit(signal), "instância comum sem sinal de saída");
        using var quit = PreLogin.CreateQuitEvent(signal);
        using var identity = WindowsIdentity.GetCurrent();
        if (!identity.IsSystem && !new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
        {
            Check(Throws<UnauthorizedAccessException>(() => { using var client = PreLogin.OpenInstance(out _, id); }),
                "conta sem elevação não pode reabrir o mutex da Central");
            Check(Throws<UnauthorizedAccessException>(() => PreLogin.AskHostToQuit(signal)) && !quit.WaitOne(0),
                "conta sem elevação não pode pedir a saída do servidor");
            return;
        }
        var other = Task.Run(() =>
        {
            using var client = PreLogin.OpenInstance(out bool created, id);
            if (created || client.WaitOne(0) || !PreLogin.AskHostToQuit(signal)) return false;
            if (!client.WaitOne(5000)) return false;
            client.ReleaseMutex();
            return true;
        });
        Check(quit.WaitOne(5000), "pedido de saída antes de abrir a janela");
        host.ReleaseMutex();
        Check(other.GetAwaiter().GetResult(), "segunda instância aguarda a primeira sair");
    }

    public class NoAccess : System.Reflection.DispatchProxy
    {
        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args) =>
            throw new InvalidOperationException("O teste não deve chamar o sensor.");
    }

    static void TestLegacy(string current, string legacy, string root)
    {
        string target = Directory.CreateDirectory(Path.Combine(root, "legado")).FullName;
        foreach (var f in Directory.GetFiles(legacy))
            File.Copy(f, Path.Combine(target, Path.GetFileName(f)));
        Check(Installer.Deploy(current, target, Installer.Current) == Installer.Current, "atualização real 3.27.1 para 3.28.1 em pasta temporária");
        var expected = new Version(3, 27, 1);
        Check(Installer.Deploy(Path.Combine(target, "anterior"), target, expected, false) == expected &&
            Installer.Verify(target) == expected, "reversão e verificação da versão pública 3.27.1");
    }

    // A atualização acontece com o exe antigo carregado no mesmo caminho: o Windows responde a versão
    // dele para esse caminho mesmo depois da troca. Uma DLL do sistema faz o papel do programa antigo.
    static void TestUpdateOverRunning(string package, string root, Version version)
    {
        string target = Directory.CreateDirectory(Path.Combine(root, "em-uso")).FullName;
        string exe = Path.Combine(target, Installer.ExeName);
        File.Copy(Path.Combine(Environment.SystemDirectory, "version.dll"), exe);
        var handle = System.Runtime.InteropServices.NativeLibrary.Load(exe);
        try
        {
            Check(Installer.Deploy(package, target, version, savePrevious: false) == version, "atualização com o programa antigo em uso");
        }
        finally { System.Runtime.InteropServices.NativeLibrary.Free(handle); }
    }

    static void TestPackage(string package, string root)
    {
        var target = Path.Combine(root, "instalado");
        var version = Installer.Current;
        Check(Installer.Verify(package, version) == version, "pacote de distribuição");
        Check(Installer.Deploy(package, target, version) == version, "instalação isolada");
        TestUpdateOverRunning(package, root, version);
        string font = Path.Combine(target, "QuestPDF.Fonts.Lato.br");
        File.AppendAllText(font, "X");
        Check(Throws<InvalidDataException>(() => Installer.Verify(target)), "adulteração rejeitada");
        Check(Installer.Deploy(package, target, version) == version, "reparo isolado");
        File.WriteAllText(font, "anterior");
        Installer.WriteManifest(target);
        using (File.Open(Path.Combine(target, Installer.ExeName), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Check(Throws<IOException>(() => Installer.Deploy(package, target, version)) && File.ReadAllText(font) == "anterior",
                "falha na troca com destino bloqueado e restauração de arquivo anterior");
        }
        Check(Installer.Deploy(package, target, version) == version && File.ReadAllText(Path.Combine(target, "anterior", "QuestPDF.Fonts.Lato.br")) == "anterior",
            "backup verificado");
        Check(Installer.Deploy(Path.Combine(target, "anterior"), target, null, false) == version && File.ReadAllText(font) == "anterior",
            "reversão explícita");
        File.Delete(font);
        Check(Throws<InvalidDataException>(() => Installer.Deploy(target, Path.Combine(root, "incompleta"), version)), "pacote incompleto rejeitado");
    }
}
