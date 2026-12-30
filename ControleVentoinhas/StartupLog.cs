using System.Diagnostics;
using System.IO.Compression;
using System.Text;

namespace ControleVentoinhas;

// Só identificadores fixos de etapa. Nunca usar caminhos, argumentos, configuração, mensagens
// de exceções, URLs, respostas de serviços, identificadores de sensores ou dados de dispositivos.
internal static class StartupLog
{
    const int Limit = 512 * 1024, Keep = 12;
    static readonly object Gate = new();
    static readonly Stopwatch Clock = Stopwatch.StartNew();
    static string? _file;
    static string Marker => Path.Combine(Folder, "execucao");
    internal static string Folder { get; private set; } = "";
    internal static bool Available => _file != null;
    internal static int Failures { get; private set; }
    internal static string LastStage { get; private set; } = "";
    internal static string Previous { get; private set; } = "";
    static bool _active;
    static readonly int _owner = Environment.CurrentManagedThreadId;

    internal static void Open(string? testFolder = null)
    {
        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Path.GetTempPath() })
        {
            try
            {
                Folder = testFolder ?? Path.Combine(root, "CentralDoPC", "Diagnostico");
                Directory.CreateDirectory(Folder);
                NewFile();
                Write($"INICIO v{typeof(StartupLog).Assembly.GetName().Version} .NET {Environment.Version} Windows {Environment.OSVersion.Version} PID {Environment.ProcessId}");
                if (Available) return;
            }
            catch { _file = null; }
        }
    }

    static void NewFile()
    {
        _file = Path.Combine(Folder, $"inicio-{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}-{Environment.ProcessId}.log");
        using (File.Create(_file)) { }
        foreach (var old in Directory.GetFiles(Folder, "inicio-*.log").OrderDescending().Skip(Keep))
            try { File.Delete(old); } catch { }
    }

    // Só a instância normal, dona do mutex, altera o contador. Uma sessão do modo seguro
    // ou de manutenção não apaga indícios de uma queda anterior.
    internal static void Inspect()
    {
        Failures = 0;
        Previous = "";
        if (!Available || !File.Exists(Marker)) return;
        try
        {
            var data = File.ReadAllLines(Marker);
            Failures = data.Length > 0 && int.TryParse(data[0], out int n) ? Math.Clamp(n, 1, 999) : 1;
            // Apenas nomes de etapas técnicas, sem copiar o conteúdo de um arquivo para o log.
            if (data.Length == 2 && data[1].Length <= 80 && data[1].All(c => char.IsLetterOrDigit(c) || " .-_".Contains(c)))
                Previous = data[1];
            Write($"SAIDA INESPERADA anterior, consecutivas={Failures} etapa={Previous}");
        }
        catch (Exception ex) { Error("marcador.leitura", ex); }
    }

    internal static void Begin()
    {
        _active = true;
        Mark("inicializacao");
    }

    internal static void Complete()
    {
        if (!_active) return;
        _active = false;
        Write("ENCERRAMENTO NORMAL");
        try { if (Available) File.Delete(Marker); }
        catch (Exception ex) { Error("marcador.fim", ex); }
    }

    internal static void Mark(string stage)
    {
        lock (Gate)
        {
            // Trabalhos auxiliares não apagam a última etapa da thread de interface.
            if (Environment.CurrentManagedThreadId != _owner) { Write("ETAPA " + stage); return; }
            LastStage = stage;
            Write("ETAPA " + stage);
            if (!_active || !Available) return;
            try
            {
                File.WriteAllText(Marker + ".tmp", $"{Failures + 1}\n{stage}");
                File.Move(Marker + ".tmp", Marker, true);
            }
            catch (Exception ex) { Error("marcador.gravacao", ex); }
        }
    }

    internal static void Run(string name, Action action) =>
        Run(name, () => { action(); return true; });

    internal static T Run<T>(string name, Func<T> action)
    {
        Mark(name);
        long start = Stopwatch.GetTimestamp();
        try
        {
            T value = action();
            Write($"OK {name} {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} ms");
            return value;
        }
        catch (Exception ex)
        {
            Write($"FALHA {name} {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} ms");
            Error(name, ex);
            throw;
        }
    }

    internal static void Error(string stage, Exception error)
    {
        try
        {
            var sb = new StringBuilder($"ERRO {stage}");
            for (Exception? ex = error; ex != null && sb.Length < 16000; ex = ex.InnerException)
            {
                sb.Append($" {ex.GetType().FullName} 0x{ex.HResult:X8}");
                // A mensagem (caminhos, nomes) só entra nas etapas da atualização, sem a pasta do usuário.
                if (stage.StartsWith("atualizacao.", StringComparison.Ordinal))
                    sb.Append(": ").Append(ex.Message.ReplaceLineEndings(" ").Replace(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "%USERPROFILE%"));
                foreach (var frame in new StackTrace(ex, true).GetFrames().Take(32))
                {
                    var method = frame.GetMethod();
                    sb.Append($"\n  {method?.DeclaringType?.FullName}.{method?.Name} L{frame.GetFileLineNumber()} IL{frame.GetILOffset()}");
                }
            }
            Write(sb.ToString());
        }
        catch { Write("ERRO sem pilha"); }
    }

    internal static void Write(string message)
    {
        lock (Gate)
        {
            if (_file == null) return;
            try
            {
                byte[] bytes = Encoding.UTF8.GetBytes($"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} +{Clock.ElapsedMilliseconds}ms T{Environment.CurrentManagedThreadId} {message}\r\n");
                if (!File.Exists(_file) || new FileInfo(_file).Length + bytes.Length > Limit) NewFile();
                using var f = new FileStream(_file!, FileMode.Append, FileAccess.Write, FileShare.Read);
                f.Write(bytes);
                f.Flush(true);
            }
            catch { _file = null; }
        }
    }

    internal static void Export(string target)
    {
        lock (Gate)
        {
            if (!Available) throw new IOException();
            using var zip = ZipFile.Open(target, ZipArchiveMode.Create);
            foreach (string path in Directory.GetFiles(Folder, "inicio-*.log").OrderDescending().Take(Keep))
            {
                var file = new FileInfo(path);
                if (file.Length <= Limit && !file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    zip.CreateEntryFromFile(path, file.Name);
            }
            using var summary = new StreamWriter(zip.CreateEntry("resumo.txt").Open());
            summary.WriteLine($"Central do PC {AppInfo.Version}\nInterrupções consecutivas {Failures}\nÚltima etapa anterior {Previous}\nEtapa atual {LastStage}");
            summary.WriteLine("Somente registros técnicos. Configurações, dumps, perfis e sessões não estão incluídos.");
        }
    }
}
