using System.Text.Json;
using Scada.Core.Models;
using Scada.Server.Screens.Validators;

namespace Scada.Server.Tests.DomainRules;

public sealed class ScreenReferenceRulesTests
{
    [Fact]
    public void PublishedTargetsAreDistinctAndWrongShapeIsMarkedUnreadable()
    {
        var json = JsonSerializer.Serialize(new ScreenDocument
        {
            Nodes =
            [
                new ScreenNode { Id = "a", Action = new ScreenAction { Type = "navigate", ScreenId = 7 } },
                new ScreenNode { Id = "b", Action = new ScreenAction { Type = "popup", ScreenId = 7 } },
                new ScreenNode { Id = "c", Action = new ScreenAction { Type = "navigate", ScreenId = 9 } }
            ]
        });
        Assert.Equal(new[] { 7, 9 }, ScreenReferenceRules.PublishedTargets(json, out var unreadable));
        Assert.False(unreadable);
        Assert.Empty(ScreenReferenceRules.PublishedTargets("{broken", out unreadable));
        Assert.True(unreadable);
    }

    [Fact]
    public void PublishedReferencesFindsMatchingTargetOnly()
    {
        var json = JsonSerializer.Serialize(new ScreenDocument
        {
            Nodes = [new ScreenNode { Id = "a", Action = new ScreenAction { Type = "navigate", ScreenId = 42 } }]
        });
        Assert.True(ScreenReferenceRules.PublishedReferences(json, 42, out _));
        Assert.False(ScreenReferenceRules.PublishedReferences(json, 43, out _));
    }

    [Fact]
    public void ThumbnailOmitsHiddenNodesAndTruncatesAfter400()
    {
        var document = new ScreenDocument
        {
            Nodes = Enumerable.Range(0, 401).Select(i => new ScreenNode { Id = $"n{i}", Type = "image", Text = new string('x', 80) }).ToList()
        };
        document.Nodes.Insert(0, new ScreenNode { Id = "hidden", Hidden = true });

        var thumbnail = ScreenReferenceRules.BuildThumbnail(document);
        Assert.True(thumbnail.Truncated);
        Assert.Equal(400, thumbnail.Nodes.Count);
        Assert.Equal(40, ScreenReferenceRules.ShortThumbnailText(new string('x', 80))!.Length);
        Assert.Null(thumbnail.Nodes[0].Text);
    }

    [Fact]
    public void LayoutRefsExtractScreenRegionsOnly()
    {
        var layout = new HmiLayoutDocument
        {
            Monitors =
            [
                new HmiMonitor
                {
                    Regions =
                    [
                        new HmiRegion { Kind = "screen", ScreenId = 5 },
                        new HmiRegion { Kind = "chart", ScreenId = 9 }
                    ]
                }
            ]
        };
        Assert.Equal(new[] { 5 }, ScreenReferenceRules.ScreenRefs(JsonSerializer.Serialize(layout)));
        Assert.Empty(ScreenReferenceRules.ScreenRefs(null));
    }
}
