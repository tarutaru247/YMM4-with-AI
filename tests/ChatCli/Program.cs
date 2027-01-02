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
    string? WarmupCheck(string input)
    {
        if (input.Contains("準備を完了してください") && input.Contains("AI-操作ガイド.md") && input.Contains("AI-編集ルール.md"))
            return Environment.GetEnvironmentVariable("YMM4_TEST_WARMUP_REPLY") ?? " 準備完了\n";
        return null;
    }
    if (name == "agy")
    {
        int turn = 0;
        while (Console.In.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            turn++;
            var prompt = JsonDocument.Parse(line).RootElement.GetProperty("message").GetProperty("content").GetString()!;
            if (WarmupCheck(prompt) is { } ready)
            {
                Emit(new { @event = "result", result = new { status = "SUCCESS", conversation_id = id, response = ready } });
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
    if (WarmupCheck(singlePrompt) is { } warmupOut)
    {
        if (name == "codex")
        {
            Emit(new { type = "thread.started", thread_id = id });
            Emit(new { type = "item.completed", item = new { type = "agent_message", text = warmupOut } });
            Emit(new { type = "turn.completed" });
        }
        else Emit(new { type = "result", subtype = "success", is_error = false, session_id = id, result = warmupOut });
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
CheckAccess("""{"command":"get-animation"}""", true);
CheckAccess("""{"command":"snapshots"}""", true);
CheckAccess("""{"command":"capture-preview"}""", true);
CheckAccess("""{"command":"export-audio"}""", true);
CheckAccess("""{"command":"batch","commands":[{"command":"timeline"},{"command":"get-item"},{"command":"get-animation"}]}""", true);
foreach (var forbidden in new[]{"add-text","set-animation","delete","save-as","play","export-video","snapshot","rollback","reply-instruction","instructions","wait-instruction","shell"})
    CheckAccess(JsonSerializer.Serialize(new {command=forbidden}), false);
CheckAccess("""{"command":"batch","commands":[{"command":"timeline"},{"command":"set-animation"}]}""", false);
CheckAccess("""{"command":"batch","commands":[{"command":"timeline"},{"command":"delete"}]}""", false);
CheckAccess("""{"command":"timeline","Command":"delete"}""", false);
CheckAccess("""{"command":"batch","commands":[{"command":"batch"}]}""", false);
var allEdit = new BridgePermissions(true, true, true, true, false, ReadPreview: false, ReadAudio: false);
void CheckCustomAccess(BridgePermissions perms, string json, bool expected)
{
    using var doc = JsonDocument.Parse(json);
    try { BridgeCommands.CheckCliRequest(doc.RootElement, perms); }
    catch (Exception ex) when (!expected && ex is UnauthorizedAccessException or InvalidDataException) { return; }
    if (!expected) throw new Exception("Unexpected grant: " + json);
}
CheckCustomAccess(allEdit, """{"command":"capture-preview"}""", false);
CheckCustomAccess(allEdit, """{"command":"export-audio"}""", false);
CheckCustomAccess(allEdit, """{"command":"snapshot"}""", true);
CheckCustomAccess(allEdit, """{"command":"rollback"}""", true);
CheckCustomAccess(allEdit, """{"command":"batch","commands":[{"command":"rollback"}]}""", false);
var videoOn = new BridgePermissions(true, false, false, false, false, ReadVideo: true);
CheckCustomAccess(videoOn, """{"command":"export-video"}""", true);
var legacyPerms = JsonSerializer.Deserialize<BridgePermissions>("""{"ReadTimeline":true,"Playback":true,"EditTimeline":true,"SaveAs":true}""")!;
if (!legacyPerms.ReadPreview || !legacyPerms.ReadAudio || !legacyPerms.CompressPreview || legacyPerms.ReadVideo || legacyPerms.VideoMaxWidth != 854 || legacyPerms.VideoMaxHeight != 480 || legacyPerms.VideoFps != 5 || !legacyPerms.VideoIncludeAudio || legacyPerms.VideoMaxSeconds != 60 || legacyPerms.SuppressNvencPrompt)
    throw new Exception("Legacy permissions.json defaults mismatch");
int beforeTurnCount = 0;
CliChat.BeforeTurn = _ => beforeTurnCount++;
Console.WriteLine("v0.3 command permissions and legacy settings: PASS");
foreach (var toolMode in new[] { ChatMode.Codex, ChatMode.Antigravity, ChatMode.Claude })
{
    var options = CliChat.StartInfo(toolMode, "tool.exe", null).ArgumentList;
    if (toolMode == ChatMode.Codex && (!options.Contains("--approve-for-me") || options.Contains("read-only") || options.Contains("shell_tool"))) throw new Exception("codex flags");
    if (toolMode == ChatMode.Claude && (options.Contains("dontAsk") || options.Contains("--tools"))) throw new Exception("claude flags");
    if (toolMode == ChatMode.Antigravity && (!options.Contains("--mode") || options.Contains("--sandbox") || !options.Any(v => v.Contains("Invoke-Ymm4") && v.Contains("allow"))))
        throw new Exception("agy flags");
}
if (CliChat.StartInfo(ChatMode.Antigravity, "agy.exe", null, "gemini-4-neon-medium", "low").ArgumentList.Contains("--effort"))
    throw new Exception("agy model+effort conflict");
Console.WriteLine("CLI launch flags: PASS");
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
foreach (var mode in new[] { ChatMode.Codex, ChatMode.Antigravity, ChatMode.Claude })
{
    CliChat.Reset();
    Environment.SetEnvironmentVariable("YMM4_TEST_WARMUP_REPLY", "読み込み失敗。準備完了ではありません。");
    try
    {
        await CliChat.StartSessionAsync(mode);
        if (CliChat.HasSession || CliChat.LastStartError?.Contains("準備完了") != true)
            throw new Exception("invalid warmup accepted " + mode);
    }
    finally { Environment.SetEnvironmentVariable("YMM4_TEST_WARMUP_REPLY", null); }
    await CliChat.StartSessionAsync(mode);
    if (CliChat.LastStartError != null) throw new Exception("warmup retry " + mode);
    if (!CliChat.HasSession) throw new Exception("warmup " + CliChat.LastStartError);
    await Check(InstructionHub.Enqueue(text, context, mode), "続き");
    CliChat.Reset();
    var first = InstructionHub.Enqueue(text, context, mode);
    var cancel = InstructionHub.Enqueue("cancel", null, mode);
    if (!InstructionHub.Cancel(cancel.Id)) throw new Exception("cancel");
    await Check(first, "新規");
    File.AppendAllText(rules, "\n更新 " + mode);
    await Check(InstructionHub.Enqueue(text, context, mode), "続き");
    CliChat.Reset();
    await Check(InstructionHub.Enqueue(text, context, mode), "新規");
    Console.WriteLine($"{mode}: PASS");
}
File.WriteAllText(rules,"");
CliChat.EnsureEditingRules();
await Check(InstructionHub.Enqueue(text,context,ChatMode.Claude),"空",InstructionStatus.Failed);
File.Move(rules,rules+"."+Guid.NewGuid());
await Check(InstructionHub.Enqueue(text,context,ChatMode.Claude),"ありません",InstructionStatus.Failed);
if (InstructionHub.Snapshot(externalOnly:true).Length!=0 || waiter.IsCompleted) throw new Exception("route");
if (beforeTurnCount < 1) throw new Exception("BeforeTurn hook was not invoked");
CliChat.BeforeTurn = null;
var manual = InstructionHub.Enqueue("manual",null);
if ((await waiter)?.Id!=manual.Id) throw new Exception("manual");
InstructionHub.Reply(manual.Id,"ok","completed");
Console.WriteLine("Missing/empty rules, routing, external reply: PASS");
return 0;
