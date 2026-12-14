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
    var prompt = Console.In.ReadToEnd();
    if (name == "agy")
        prompt = JsonDocument.Parse(prompt).RootElement.GetProperty("message").GetProperty("content").GetString()!;
    var next = args.Contains(id.ToString());
    var data = JsonDocument.Parse(prompt.Split("--- 今回の指示 ---").Last()).RootElement;
    if (!prompt.Contains(File.ReadAllText("AI-操作ガイド.md")) ||
        !prompt.Contains(File.ReadAllText("AI-編集ルール.md")) ||
        !prompt.Contains("ProcessId=") || data.GetProperty("text").GetString() != text ||
        data.GetProperty("context").GetProperty("currentFrame").GetInt32() != 55 ||
        args.Any(x => x.Contains("日本語"))) return 2;
    if (next && !args.Contains(name switch { "agy" => "--conversation", "claude" => "--resume", _ => "resume" })) return 3;
    var reply = next ? "続き" : "新規";
    void Emit(object o) => Console.WriteLine(JsonSerializer.Serialize(o));
    if (name == "codex")
    {
        Emit(new {type="thread.started",thread_id=id});
        Emit(new {type="item.completed",item=new {type="agent_message",text=reply}});
        Emit(new {type="turn.completed"});
    }
    if (name == "agy") Emit(new { @event="result",result=new {status="SUCCESS",conversation_id=id,response=reply}});
    if (name == "claude") Emit(new {type="result",subtype="success",is_error=false,session_id=id,result=reply});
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
