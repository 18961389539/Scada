using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using HistoryValue = Scada.Core.Models.HistoryValue;

namespace Scada.Server.Tests;

public sealed class HistoryRawRowsEndpointTests(AuthorizationTests.Site site) : IClassFixture<AuthorizationTests.Site>
{
    [Fact]
    public async Task CursorPagesRawRowsAndRejectsInvalidCursorOversizeRangeAndCrossArea()
    {
        var store = site.Services.GetRequiredService<IHistoryStore>();
        var start = new DateTimeOffset(2026, 12, 20, 8, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        await store.WriteRawAsync(Enumerable.Range(0, 5)
            .Select(i => new HistoryValue(site.TagA, start + i * 1000L, i + 0.5, TagQuality.Good, Simulated: i == 2))
            .ToList(), default);

        var admin = await site.ClientAsync("admin");
        var baseUrl = $"/api/history/rows?tagIds={site.TagA}&from={start}&to={start + 10_000}&limit=2";
        var first = await admin.GetFromJsonAsync<JsonElement>(baseUrl);
        Assert.Equal(2, first.GetProperty("items").GetArrayLength());
        Assert.True(first.GetProperty("hasMore").GetBoolean());
        Assert.Equal(2, first.GetProperty("limit").GetInt32());
        var cursor1 = first.GetProperty("nextCursor").GetString();
        Assert.False(string.IsNullOrWhiteSpace(cursor1));
        var firstItem = first.GetProperty("items")[0];
        Assert.Equal(site.TagA, firstItem.GetProperty("tagId").GetInt32());
        Assert.Equal(start, firstItem.GetProperty("ts").GetInt64());
        Assert.Equal(0.5, firstItem.GetProperty("value").GetDouble());
        Assert.Equal("Good", firstItem.GetProperty("quality").GetString());

        var second = await admin.GetFromJsonAsync<JsonElement>($"{baseUrl}&cursor={Uri.EscapeDataString(cursor1!)}");
        Assert.Equal(2, second.GetProperty("items").GetArrayLength());
        Assert.True(second.GetProperty("items")[0].GetProperty("simulated").GetBoolean()); // 第 3 条（index=2）为仿真点
        Assert.Equal(start + 2000, second.GetProperty("items")[0].GetProperty("ts").GetInt64());
        Assert.True(second.GetProperty("hasMore").GetBoolean());
        var cursor2 = second.GetProperty("nextCursor").GetString()!;

        var third = await admin.GetFromJsonAsync<JsonElement>($"{baseUrl}&cursor={Uri.EscapeDataString(cursor2)}");
        Assert.Equal(1, third.GetProperty("items").GetArrayLength());
        Assert.False(third.GetProperty("hasMore").GetBoolean());
        Assert.Equal(JsonValueKind.Null, third.GetProperty("nextCursor").ValueKind);
        Assert.Equal(start + 4000, third.GetProperty("items")[0].GetProperty("ts").GetInt64());
        // 不透明游标在响应头同步给出，供通用客户端读取。
        var headers = (await admin.GetAsync(baseUrl)).Headers;
        Assert.Equal("1", Assert.Single(headers.GetValues("X-Scada-More")));
        Assert.False(string.IsNullOrWhiteSpace(Assert.Single(headers.GetValues("X-Scada-Next"))));

        var invalid = await admin.GetAsync($"{baseUrl}&cursor=not-a-cursor");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Contains("invalid_cursor", await invalid.Content.ReadAsStringAsync());

        var tooLong = await admin.GetAsync($"/api/history/rows?tagIds={site.TagA}&from={start}&to={start + 7 * 3600_000L}");
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);

        var operatorA = await site.ClientAsync("opA");
        Assert.Equal(HttpStatusCode.OK, (await operatorA.GetAsync(baseUrl)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await operatorA.GetAsync($"/api/history/rows?tagIds={site.TagB}&from={start}&to={start + 10_000}")).StatusCode);
        using var anonymous = site.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(baseUrl)).StatusCode);
    }
}
