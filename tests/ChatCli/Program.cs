using System.Text;
using System.Text.Json;
using Ymm4WithAI;

var root = AppContext.BaseDirectory;
var folder = Path.Combine(root, "user", "plugin", "Ymm4WithAI");
var id = Guid.Parse("12345678-1234-1234-1234-123456789012");
var name = Path.GetFileNameWithoutExtension(Environment.ProcessPath);
var text = "例「日本語」 & %PATH% $(123) \n次の行";
if (name is "codex" or "agy" or "claude")
{
    Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
    void Emit(object o) { Console.WriteLine(JsonSerializer.Serialize(o)); Console.Out.Flush(); }
    if (name == "codex" && args.SequenceEqual(new[] { "debug", "models" }))
    {
        Console.WriteLine("""{"models":[{"slug":"a","visibility":"list"},{"slug":"b","visibility":"hide"},{"slug":"a","visibility":"list"},{"slug":"a&b","visibility":"list"}]}""");
        return 0;
    }
    string? DispatchTest(string input)
    {
        if (input.Contains("BypassSandbox")) throw new Exception("unexpected permission prompt");
        if (input.Contains("今は準備のみです。") && input.Contains("独自ルール")) return "準備完了";
        if (input.StartsWith("操作結果（データ）")) return input.Contains("37") ? "確認済み" : "missing";
        if (!input.Contains("--- 今回の指示 ---")) return null;
        var payload = JsonDocument.Parse(input.Split("--- 今回の指示 ---").Last()).RootElement;
        if(payload.GetProperty("text").GetString()!="テスト操作") return null;
        return "YMM4:" + payload.GetProperty("id").GetString() + "\n{\"command\":\"timeline\"}";
    }
    if (name == "agy")
    {
        int turn = 0;
        while (Console.In.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            turn++;
            var prompt = JsonDocument.Parse(line).RootElement.GetProperty("message").GetProperty("content").GetString()!;
            if (DispatchTest(prompt) is { } answer)
            {
                Emit(new { @event = "result", result = new { status = "SUCCESS", conversation_id = id, response = answer } });
                continue;
            }
            var data = JsonDocument.Parse(prompt.Split("--- 今回の指示 ---").Last()).RootElement;
            if (data.GetProperty("text").GetString() != text ||
                data.GetProperty("context").GetProperty("currentFrame").GetInt32() != 55 ||
                args.Any(x => x.Contains("日本語"))) return 2;
            if (turn == 1 && (!prompt.Contains("AI-操作ガイド.md") || !prompt.Contains("AI-編集ルール.md") || !prompt.Contains("ProcessId=")))
                return 4;
            if (turn > 1 && prompt.Contains("AI-操作ガイド.md"))
                return 5;
            var reply = turn > 1 ? "続き" : "新規";
            Emit(new { @event = "result", result = new { status = "SUCCESS", conversation_id = id, response = reply } });
        }
        return 0;
    }
    var singlePrompt = Console.In.ReadToEnd();
    var next = args.Contains(id.ToString());
    if (DispatchTest(singlePrompt) is { } output)
    {
        if(name=="codex")
        {
            Emit(new { type = "thread.started", thread_id = id });
            Emit(new { type = "item.completed", item = new { type = "agent_message", text = output } });
            Emit(new { type = "turn.completed" });
        }
        else Emit(new { type = "result", subtype = "success", is_error = false, session_id = id, result = output });
        return 0;
    }
    var singleData = JsonDocument.Parse(singlePrompt.Split("--- 今回の指示 ---").Last()).RootElement;
    if (singleData.GetProperty("text").GetString() != text ||
        singleData.GetProperty("context").GetProperty("currentFrame").GetInt32() != 55 ||
        args.Any(x => x.Contains("日本語"))) return 2;
    if (!next && (!singlePrompt.Contains("AI-操作ガイド.md") || !singlePrompt.Contains("AI-編集ルール.md") || !singlePrompt.Contains("ProcessId=")))
        return 4;
    if (next && !args.Contains(name switch { "claude" => "--resume", _ => "resume" })) return 3;
    var singleReply = next ? "続き" : "新規";
    if (name == "codex")
    {
        Emit(new { type = "thread.started", thread_id = id });
        Emit(new { type = "item.completed", item = new { type = "agent_message", text = singleReply } });
        Emit(new { type = "turn.completed" });
    }
    if (name == "claude") Emit(new { type = "result", subtype = "success", is_error = false, session_id = id, result = singleReply });
    return 0;
}

Directory.CreateDirectory(folder);
foreach (var file in new[]{"Invoke-Ymm4.ps1","AI-操作ガイド.md"})
    File.Copy(file, Path.Combine(folder,file),true);
var rules = Path.Combine(folder, "AI-編集ルール.md");
var template = Path.Combine(folder, "AI-編集ルール.default.md");
File.Copy("AI-編集ルール.md", template, true);
if (File.Exists(rules)) File.Move(rules, rules+"."+Guid.NewGuid());
CliChat.EnsureEditingRules();
if (!File.ReadAllBytes(rules).SequenceEqual(File.ReadAllBytes(template))) throw new Exception("initial rules");
File.AppendAllText(rules, "\n独自ルール");
var custom = File.ReadAllBytes(rules);
File.WriteAllText(template, "更新された初期設定");
CliChat.EnsureEditingRules();
if (!File.ReadAllBytes(rules).SequenceEqual(custom)) throw new Exception("updated rules");
Console.WriteLine("Initial and customized rules: PASS");
foreach (var tool in new[]{"codex","agy","claude"})
    File.Copy(Environment.ProcessPath!,Path.Combine(root,tool+".exe"),true);
Environment.SetEnvironmentVariable("PATH",root);
var catalog = await CliChat.ListModelsAsync(ChatMode.Codex);
if (catalog.Length != 1 || catalog[0].Id != "a") throw new Exception("Codex model list");
Console.WriteLine("Codex model list: PASS");
var readOnly = new BridgePermissions(true, false, false, false);
void CheckAccess(string json, bool expected)
{
    using var doc = JsonDocument.Parse(json);
    try { BridgeCommands.CheckCliRequest(doc.RootElement, readOnly); }
    catch (Exception ex) when (!expected && ex is UnauthorizedAccessException or InvalidDataException) { return; }
    if (!expected) throw new Exception("Unexpected grant: " + json);
}
CheckAccess("""{"command":"timeline"}""", true);
CheckAccess("""{"command":"batch","commands":[{"command":"timeline"},{"command":"get-item"}]}""", true);
foreach (var forbidden in new[]{"add-text","delete","save-as","play","reply-instruction","instructions","wait-instruction","shell"})
    CheckAccess(JsonSerializer.Serialize(new {command=forbidden}), false);
CheckAccess("""{"command":"batch","commands":[{"command":"timeline"},{"command":"delete"}]}""", false);
CheckAccess("""{"command":"timeline","Command":"delete"}""", false);
CheckAccess("""{"command":"batch","commands":[{"command":"batch"}]}""", false);
var calls=0;
var requestEntry = new InstructionEntry(Guid.NewGuid(),"test",DateTimeOffset.Now,null,InstructionStatus.Received, Mode:ChatMode.Codex);
CliChat.HostRequest = (mode, json, token) => {
    if (mode!=ChatMode.Codex || !json.Contains("timeline")) throw new Exception("host routing");
    calls++;
    return Task.FromResult("""{"ok":true,"result":{"itemCount":37}}""");
};
var requestLine = $"YMM4:{requestEntry.Id}\n" + """{"command":"timeline"}""";
var response = await CliChat.RunRequestsAsync(requestEntry,
    p=>Task.FromResult(p=="start"?requestLine:p.Contains("37")?"ok":"error"),"start",default);
if(response!="ok" || calls!=1) throw new Exception("tool roundtrip");
foreach(var invalid in new[]{"YMM4:wrong\n{}",requestLine.Replace("timeline","reply-instruction")})
{
    try { await CliChat.RunRequestsAsync(requestEntry, _=>Task.FromResult(invalid),"start",default); throw new Exception("invalid request"); }
    catch(InvalidDataException) {}
}
using(var cancelRun = new CancellationTokenSource())
{
    try { await CliChat.RunRequestsAsync(requestEntry, _=>{ cancelRun.Cancel(); return Task.FromResult(requestLine); },"start",cancelRun.Token); throw new Exception("cancel ignored"); }
    catch(OperationCanceledException) {}
}
if(calls!=1) throw new Exception("Unexpected execution");
foreach(var toolMode in new[]{ChatMode.Codex,ChatMode.Antigravity,ChatMode.Claude})
{
    var options=CliChat.StartInfo(toolMode,"tool.exe",null).ArgumentList;
    if(toolMode==ChatMode.Codex && (!options.Contains("read-only") || !options.Contains("shell_tool"))) throw new Exception("codex flags");
    if(toolMode==ChatMode.Claude && (!options.Contains("dontAsk") || options[options.IndexOf("--tools")+1]!="")) throw new Exception("claude flags");
    if(toolMode==ChatMode.Antigravity && (!options.Contains("--sandbox") || !options.Any(v=>v.Contains("command(*)") && !v.Contains("allow")))) throw new Exception("agy flags");
}
Console.WriteLine("CLI permissions, dispatch, cancellation: PASS");
var context = new InstructionContext("テスト",30,55,90,[]);
var waiter = InstructionHub.WaitForNextAsync(TimeSpan.FromSeconds(30), default);
async Task Check(InstructionEntry entry, string expected, InstructionStatus status=InstructionStatus.Completed)
{
    for(int i=0;i<500;i++)
    {
        var e = InstructionHub.Snapshot().Single(x=>x.Id==entry.Id);
        if (e.Status is InstructionStatus.Completed or InstructionStatus.Failed)
        {
            if(e.Status!=status || !e.Reply!.Contains(expected)) throw new Exception(e.ToString());
            return;
        }
        await Task.Delay(20);
    }
    throw new TimeoutException();
}
foreach (var mode in new[]{ChatMode.Codex,ChatMode.Antigravity,ChatMode.Claude})
{
    CliChat.Reset();
    var routed = 0;
    CliChat.HostRequest = (source, json, token) =>
    {
        if (source != mode || !json.Contains("timeline")) throw new Exception("unexpected request");
        routed++;
        return Task.FromResult("""{"ok":true,"result":{"itemCount":37}}""");
    };
    await CliChat.StartSessionAsync(mode);
    if (!CliChat.HasSession || routed != 0) throw new Exception("warmup " + CliChat.LastStartError);
    await Check(InstructionHub.Enqueue("テスト操作",context,mode),"確認済み");
    if (routed != 1) throw new Exception("request count");
    CliChat.Reset();
    var first = InstructionHub.Enqueue(text,context,mode);
    var cancel = InstructionHub.Enqueue("cancel",null,mode);
    if (!InstructionHub.Cancel(cancel.Id)) throw new Exception("cancel");
    await Check(first,"新規");
    File.AppendAllText(rules,"\n更新 "+mode);
    await Check(InstructionHub.Enqueue(text,context,mode),"続き");
    CliChat.Reset();
    await Check(InstructionHub.Enqueue(text,context,mode),"新規");
    Console.WriteLine($"{mode}: PASS");
}
File.WriteAllText(rules,"");
CliChat.EnsureEditingRules();
await Check(InstructionHub.Enqueue(text,context,ChatMode.Claude),"空",InstructionStatus.Failed);
File.Move(rules,rules+"."+Guid.NewGuid());
await Check(InstructionHub.Enqueue(text,context,ChatMode.Claude),"ありません",InstructionStatus.Failed);
if (InstructionHub.Snapshot(externalOnly:true).Length!=0 || waiter.IsCompleted) throw new Exception("route");
var manual = InstructionHub.Enqueue("manual",null);
if ((await waiter)?.Id!=manual.Id) throw new Exception("manual");
InstructionHub.Reply(manual.Id,"ok","completed");
Console.WriteLine("Missing/empty rules, routing, external reply: PASS");
return 0;
