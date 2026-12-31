using System;
using System.Collections.Generic;
using Dalamud.Game.Command;
using DeepDungeonLens.Data;
using DeepDungeonLens.Service;

namespace DeepDungeonLens;

/// <summary>
/// 主指令 <c>/ddlens</c>（子指令 cfg／openchest／pomander）。<c>/openchest</c>、<c>/pomander</c> 沿用 NecroLens 的名字讓既有巨集照常能用，
/// 但只在沒有別人註冊時才註冊：Dalamud 同名指令第二個註冊者會失敗，與 NecroLens 同時載入時以先載入的為準；
/// 被占用的名字在 <see cref="LegacyGate.Polled"/> 時再看，占用者卸載後補註冊。
/// </summary>
public class PluginCommands : IDisposable
{
    private const string MainCommand = "/ddlens";
    private readonly List<string> registered = new();
    private readonly List<(string Name, CommandInfo Info)> occupied = new();

    public PluginCommands()
    {
        Add(MainCommand, new CommandInfo((_, args) => OnMain(args))
        {
            HelpMessage = "開啟主視窗；/ddlens cfg 開設定；/ddlens openchest 開最近的寶箱；/ddlens pomander <名稱> 使用魔具。",
            ShowInHelp = true
        });

        AddIfFree("/openchest", new CommandInfo((_, _) => DungeonService.TryNearestOpenChest())
        {
            HelpMessage = Strings.PluginCommands_OpenChest_Help,
            ShowInHelp = true
        });

        AddIfFree("/pomander", new CommandInfo((_, args) => DungeonService.OnPomanderCommand(args))
        {
            HelpMessage = Strings.PluginCommands_Pomander_Help,
            ShowInHelp = true
        });

        LegacyGate.Polled += RetryOccupied;
    }

    private static void OnMain(string args)
    {
        var trimmed = args.Trim();
        var space = trimmed.IndexOf(' ');
        var sub = (space < 0 ? trimmed : trimmed[..space]).ToLowerInvariant();
        var rest = space < 0 ? string.Empty : trimmed[(space + 1)..].Trim();
        switch (sub)
        {
            case "":
                Plugin.ShowMainWindow();
                break;
            case "cfg":
            case "config":
                Plugin.ShowConfigWindow();
                break;
            case "openchest":
                DungeonService.TryNearestOpenChest();
                break;
            case "pomander":
                DungeonService.OnPomanderCommand(rest);
                break;
            default:
                util.DeepDungeonUtil.PrintChatMessage($"不認得的子指令「{sub}」。可用：cfg、openchest、pomander <名稱>");
                break;
        }
    }

    private void Add(string name, CommandInfo info)
    {
        if (CommandManager.AddHandler(name, info)) registered.Add(name);
        else PluginLog.Warning($"[DeepDungeonLens] 指令 {name} 註冊失敗（可能已被其他插件使用）");
    }

    private void AddIfFree(string name, CommandInfo info)
    {
        if (CommandManager.Commands.ContainsKey(name))
        {
            PluginLog.Information($"[DeepDungeonLens] {name} 已被其他插件註冊，先用 {MainCommand} {name[1..]}；對方卸載後會補註冊");
            occupied.Add((name, info));
            return;
        }
        Add(name, info);
    }

    // 不靠「NecroLens 卸載」那一刻：旗標翻轉時它的指令可能還沒移除，占用者也可能是別的插件。
    private void RetryOccupied()
    {
        for (var i = occupied.Count - 1; i >= 0; i--)
        {
            var (name, info) = occupied[i];
            if (CommandManager.Commands.ContainsKey(name)) continue;
            occupied.RemoveAt(i);
            Add(name, info);
            if (registered.Contains(name)) PluginLog.Information($"[DeepDungeonLens] {name} 已空出來，補註冊完成");
        }
    }

    public void Dispose()
    {
        LegacyGate.Polled -= RetryOccupied;
        occupied.Clear();
        foreach (var name in registered) CommandManager.RemoveHandler(name);
        registered.Clear();
    }
}
