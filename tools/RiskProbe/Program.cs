using System.Text;
using System.Text.Json;
using Sisyphos.RiskProbe;

// SISYPHOS risk probe.
//
// Two questions decide whether the design survives contact with Windows, and neither can be
// answered by reading anything:
//
//   1. Can I open a Windows Terminal window, keep a handle on THAT window, and close it later?
//   2. Can one elevated process type into another elevated process's terminal, and does the text
//      actually arrive at the program running inside it?
//
// I run this before touching the areas it covers, and again after. Everything printed is measured.
//
//   RiskProbe              window + courier, against `cmd /k`. Fast, free, no model involved.
//   RiskProbe --claude     the same plus a real Claude Code session: does the title survive it, does
//                          it act on what I typed, and does the transcript — the whole context
//                          meter — exist while the session is alive. Costs a few tokens.
//
// ⚠️ It steals focus several times. Do not type while it runs.

var withClaude = args.Contains("--claude", StringComparer.OrdinalIgnoreCase);

var work = Path.Combine(Path.GetTempPath(), "sisyphos-riskprobe");
if (Directory.Exists(work))
{
    try
    {
        Directory.Delete(work, recursive: true);
    }
    catch (IOException)
    {
        // A window left open from a previous run holds the folder. Not worth failing over.
    }
}

Directory.CreateDirectory(work);

var log = new StringBuilder();
var failures = 0;

void Say(string line)
{
    Console.WriteLine(line);
    log.AppendLine(line);
}

void Check(string name, bool ok, string detail)
{
    if (!ok)
    {
        failures++;
    }

    Say($"  [{(ok ? "PASS" : "FAIL")}] {name} — {detail}");
}

Say("=== SISYPHOS · sonda de risco ===");
Say($"Elevada: {Elevation.SelfElevated()}   Modo: {(withClaude ? "com claude" : "rapido")}");
Say($"Pasta:   {work}");
Say(string.Empty);

// ---------------------------------------------------------------------------------------------
Say("--- 0. O que no MEU ambiente nao pode ser herdado ---");
Say("  (uma sessao que herda CLAUDE_CODE_CHILD_SESSION nao escreve transcrito nenhum,");
Say("   e continua respondendo e editando arquivos — so a medicao some)");

var poisoned = ChairLauncher.PoisonedNames();
Say(poisoned.Length == 0
    ? "  nenhuma — esta sonda nao foi aberta de dentro de um Claude Code"
    : "  " + string.Join(", ", poisoned));
Say(string.Empty);

// ---------------------------------------------------------------------------------------------
Say("--- 1. Abrir uma cadeira, e descobrir o que eu recebo de volta ---");

var marker = $"MARCA{Guid.NewGuid():N}"[..16];
var launcherA = ChairLauncher.WriteLauncher(
    Path.Combine(work, "launch"), "a.cmd", work, "set > env.txt & cmd /k",
    new Dictionary<string, string> { ["SISYPHOS_MARKER"] = marker, ["SISYPHOS_CHAIR"] = "A" });

var a = ChairLauncher.Open("SISYPHOS PROBE A", work, launcherA, TimeSpan.FromSeconds(15));
Check("a janela apareceu", a is not null, a?.Title ?? "nao apareceu em 15s");
if (a is null)
{
    File.WriteAllText(Path.Combine(work, "report.txt"), log.ToString());
    return 1;
}

Say($"  HWND {a.Hwnd:X}  classe {a.ClassName}  dono {Win32.DescribeProcess(a.Pid)}  " +
    $"elevado {Elevation.IsElevated(a.Pid)?.ToString() ?? "<ilegivel>"}");

Thread.Sleep(2500);

Say(string.Empty);
Say("--- 2. O ambiente que eu quis, e so ele ---");
var envFile = Path.Combine(work, "env.txt");
if (File.Exists(envFile))
{
    var env = File.ReadAllLines(envFile);
    var leaked = env
        .Where(l => (l.StartsWith("CLAUDE", StringComparison.OrdinalIgnoreCase) ||
                     l.StartsWith("AI_AGENT", StringComparison.OrdinalIgnoreCase)) &&
                    !l.EndsWith('='))
        .ToArray();

    Check("nada do ambiente do Claude vazou para a cadeira", leaked.Length == 0,
        leaked.Length == 0 ? "limpo" : $"vazou: {string.Join(", ", leaked)}");
    Check("a variavel que eu quis passar chegou", env.Any(l => l.Contains(marker, StringComparison.Ordinal)),
        "e assim que o token da ponte entra");
}
else
{
    Check("o lancador rodou", false, "env.txt nao foi escrito");
}

Say(string.Empty);
Say("--- 3. Segunda cadeira: janelas separadas, processo compartilhado ---");

var launcherB = ChairLauncher.WriteLauncher(
    Path.Combine(work, "launch"), "b.cmd", work, "cmd /k",
    new Dictionary<string, string> { ["SISYPHOS_CHAIR"] = "B" });

var b = ChairLauncher.Open("SISYPHOS PROBE B", work, launcherB, TimeSpan.FromSeconds(15));
Check("a segunda janela apareceu", b is not null, b?.Title ?? "nao apareceu");
if (b is not null)
{
    Check("sao janelas diferentes", a.Hwnd != b.Hwnd, $"A={a.Hwnd:X} B={b.Hwnd:X}");
    Say(b.Pid == a.Pid
        ? $"  MESMO processo dono ({a.Pid}) para as duas — por isso a cadeira e o HWND, nunca o pid"
        : $"  processos donos distintos: A={a.Pid} B={b.Pid}");
}

Say(string.Empty);
Say("--- 4. Correio: o texto chega, e chega nos dois sentidos ---");

var foregroundBefore = Win32.GetForegroundWindow();

bool Deliver(Win32.Found target, string text)
{
    if (!Win32.ForceForeground(target.Hwnd))
    {
        Say($"  !! nao consegui trazer {target.Title} para frente");
        return false;
    }

    Thread.Sleep(200);
    var sent = Win32.TypeInto(text, pressEnter: false);

    // Enter goes separately. A TUI that debounces a paste-shaped burst is how a message ends up
    // typed into the box and never submitted — which looks, from out here, exactly like silence.
    Thread.Sleep(400);
    Win32.TypeInto(string.Empty, pressEnter: true);
    return sent > 0;
}

var stampA = $"CHEGOU{Guid.NewGuid():N}"[..18];
Deliver(a, $"echo {stampA}> a.txt");
Thread.Sleep(1500);
Check("o texto chegou na cadeira A e o comando rodou", Landed("a.txt", stampA), stampA);

if (b is not null)
{
    var stampB = $"CHEGOU{Guid.NewGuid():N}"[..18];
    Deliver(b, $"echo {stampB}> b.txt");
    Thread.Sleep(1500);
    Check("o texto chegou na cadeira B", Landed("b.txt", stampB), stampB);

    // The pair alternates every cycle, so one delivery working proves nothing about the next.
    var back = $"VOLTEI{Guid.NewGuid():N}"[..18];
    Deliver(a, $"echo {back}>> a.txt");
    Thread.Sleep(1500);
    Check("voltar para A depois de passar por B", Landed("a.txt", back), "alternancia");
}

Say(string.Empty);
Say("--- 5. O custo da entrega: o foco do operador ---");
var foregroundAfter = Win32.GetForegroundWindow();
Say($"  foco antes {foregroundBefore:X}  depois {foregroundAfter:X}");
Say(foregroundBefore != foregroundAfter
    ? "  confirmado: a entrega rouba o foco. E o custo escrito no PRD 12.2, e o freio e o modo ocioso"
    : "  nao mudou (o foco ja era da janela alvo)");

// ---------------------------------------------------------------------------------------------
if (withClaude)
{
    Say(string.Empty);
    Say("--- 6. Uma cadeira com o claude de verdade ---");

    var claudeWork = Path.Combine(work, "claude");
    Directory.CreateDirectory(claudeWork);

    var slug = claudeWork.Replace('\\', '-').Replace('/', '-').Replace(":", "-");
    var projectDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects", slug);

    var launcherC = ChairLauncher.WriteLauncher(
        Path.Combine(work, "launch"), "c.cmd", claudeWork,
        "claude --dangerously-skip-permissions",
        new Dictionary<string, string> { ["SISYPHOS_CHAIR"] = "worker" });

    var c = ChairLauncher.Open("SISYPHOS PROBE C", claudeWork, launcherC, TimeSpan.FromSeconds(20));
    Check("a cadeira com claude abriu", c is not null, c?.Title ?? "nao apareceu");

    if (c is not null)
    {
        Say("  esperando o claude subir (25s) — digitar antes disso perde as teclas sem erro nenhum");
        Thread.Sleep(25_000);

        var now = new StringBuilder(512);
        Win32.GetWindowTextW(c.Hwnd, now, now.Capacity);
        Check("o titulo sobreviveu ao claude, que escreve o proprio",
            now.ToString().Contains("SISYPHOS PROBE C", StringComparison.OrdinalIgnoreCase),
            $"titulo: \"{now}\"");

        var stamp = $"MARCA-{Guid.NewGuid():N}"[..14];
        Deliver(c, $"Escreva o arquivo prova.txt na pasta atual contendo exatamente {stamp} e nada mais. Nao explique.");

        Say("  esperando ele trabalhar (ate 90s)...");
        var proof = Path.Combine(claudeWork, "prova.txt");
        var deadline = DateTime.UtcNow.AddSeconds(90);
        while (DateTime.UtcNow < deadline && !File.Exists(proof))
        {
            Thread.Sleep(1000);
        }

        Check("ele recebeu a instrucao e agiu", File.Exists(proof) && File.ReadAllText(proof).Contains(stamp),
            File.Exists(proof) ? "prova.txt escrito" : "nada — o texto nao chegou");

        Say(string.Empty);
        Say("--- 7. O transcrito, que e o medidor de contexto inteiro ---");
        var transcripts = Directory.Exists(projectDir) ? Directory.GetFiles(projectDir, "*.jsonl") : [];
        Check("existe transcrito com a sessao VIVA", transcripts.Length > 0,
            transcripts.Length > 0 ? Path.GetFileName(transcripts[0]) : $"nada em {projectDir}");

        if (transcripts.Length > 0)
        {
            var reading = ReadWindow(transcripts[0]);
            Check("li blocos de usage", reading.Turns > 0, $"{reading.Turns} rodadas cobradas");

            // The window is a LEVEL — the last turn's input plus BOTH cache numbers. Output stays
            // out: it is what the session produced, not what it had to read. Cache read is in
            // because it dominates a long session, and dropping it understates the window by an
            // order of magnitude.
            Say($"  JANELA: input {reading.Input} + cache_read {reading.CacheRead} + " +
                $"cache_write {reading.CacheWrite} = {reading.Window} tokens");
            Say($"  saida acumulada: {reading.Output}");
            Say("  ⚠ uma sessao recem-aberta ja custa dezenas de milhares. O teto e sobre a JANELA,");
            Say("    entao ele nao e 'trabalho ate encher' — e por isso a tela mostra 84k/150k e nao %.");

            var sizeBefore = new FileInfo(transcripts[0]).Length;
            ChairLauncher.Close(c, TimeSpan.FromSeconds(6));
            Thread.Sleep(2500);
            var sizeAfter = File.Exists(transcripts[0]) ? new FileInfo(transcripts[0]).Length : 0;
            Check("o transcrito sobreviveu ao fechamento da janela", sizeAfter >= sizeBefore && sizeAfter > 0,
                $"{sizeBefore} -> {sizeAfter} bytes");
        }
        else
        {
            ChairLauncher.Close(c, TimeSpan.FromSeconds(6));
        }
    }
}

// ---------------------------------------------------------------------------------------------
Say(string.Empty);
Say("--- 8. Fechar pela janela, nunca pelo processo ---");

foreach (var (role, chair) in new[] { ("A", a), ("B", b) }.Where(x => x.Item2 is not null))
{
    var closed = ChairLauncher.Close(chair!, TimeSpan.FromSeconds(6));
    Check($"cadeira {role} fechou por WM_CLOSE", closed, closed ? "sumiu" : "continua na tela");
    Say($"  processo dono {chair!.Pid}: " +
        (Win32.DescribeProcess(chair.Pid).StartsWith("<gone>") ? "morreu junto" : "segue vivo, com as janelas do operador"));
}

Say(string.Empty);
Say(failures == 0 ? "=== tudo passou ===" : $"=== {failures} falha(s) ===");

var report = Path.Combine(work, "report.txt");
File.WriteAllText(report, log.ToString());
Say($"relatorio: {report}");
return failures == 0 ? 0 : 1;

bool Landed(string file, string stamp)
{
    var path = Path.Combine(work, file);
    return File.Exists(path) && File.ReadAllText(path).Contains(stamp, StringComparison.Ordinal);
}

static (int Turns, long Input, long CacheRead, long CacheWrite, long Output, long Window) ReadWindow(string transcript)
{
    long input = 0, cacheRead = 0, cacheWrite = 0, output = 0;
    var turns = 0;

    foreach (var line in File.ReadAllLines(transcript))
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            if (!doc.RootElement.TryGetProperty("message", out var message) ||
                !message.TryGetProperty("usage", out var usage))
            {
                continue;
            }

            turns++;
            input = usage.TryGetProperty("input_tokens", out var i) ? i.GetInt64() : input;
            cacheRead = usage.TryGetProperty("cache_read_input_tokens", out var r) ? r.GetInt64() : cacheRead;
            cacheWrite = usage.TryGetProperty("cache_creation_input_tokens", out var w) ? w.GetInt64() : cacheWrite;
            output += usage.TryGetProperty("output_tokens", out var o) ? o.GetInt64() : 0;
        }
        catch (JsonException)
        {
            // The last line is half-written whenever the session is live, which is exactly when the
            // meter gets read. Skipping it is right; failing on it would make the meter unreadable
            // precisely when it matters.
        }
    }

    return (turns, input, cacheRead, cacheWrite, output, input + cacheRead + cacheWrite);
}
