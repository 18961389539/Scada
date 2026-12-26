using Scada.Core.Models;

namespace Scada.Server.Screens;

// 与 web/src/screens/screenTags.ts 的 collectScreenTags 同一组来源。
// 只扫已发布文档的顶层图元，模板内部占位符不展开。
public static class ScreenTagCollector
{
    public static IEnumerable<int> TagIds(ScreenDocument? document)
    {
        if (document?.Nodes is null) yield break;
        foreach (var node in document.Nodes)
        {
            if (node is null) continue;
            if (node.TagId is int tagId) yield return tagId;
            if (node.AlarmTagId is int alarmTagId) yield return alarmTagId;
            if (node.Animation?.TagId is int animationTagId) yield return animationTagId;
            if (node.Action?.TagId is int actionTagId) yield return actionTagId;
            if (node.Tags is not null) foreach (var id in node.Tags) yield return id;
            if (node.Bindings is not null) foreach (var binding in node.Bindings) if (binding?.TagId is int bindingTagId) yield return bindingTagId;
            if (node.ComponentBindings is not null) foreach (var binding in node.ComponentBindings) if (binding?.TagId is int componentTagId) yield return componentTagId;
            if (node.Commands is not null) foreach (var command in node.Commands) if (command?.TagId is int commandTagId) yield return commandTagId;
        }
    }
}
