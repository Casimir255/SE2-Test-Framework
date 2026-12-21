using System.Text.Json;
using SE2.TestFramework.Protocol;
using Xunit;

namespace SE2.TestFramework.Protocol.Tests;

public class ProtocolTests
{
    [Fact]
    public void Request_serializes_as_jsonrpc_2_with_camelCase_params()
    {
        var req = JsonRpcRequest.Create(7, Methods.PlayerTeleport, new TeleportParams { Position = new Vec3(1, 2.5, -3) });
        string json = JsonSerializer.Serialize(req, Json.Options);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("2.0", root.GetProperty("jsonrpc").GetString());
        Assert.Equal(7, root.GetProperty("id").GetInt64());
        Assert.Equal("player.teleport", root.GetProperty("method").GetString());
        var pos = root.GetProperty("params").GetProperty("position");
        Assert.Equal(2.5, pos.GetProperty("y").GetDouble());
        Assert.False(root.GetProperty("params").TryGetProperty("orientation", out _)); // nulls omitted
    }

    [Fact]
    public void Request_round_trips_and_params_deserialize()
    {
        var query = new EntitiesQueryParams { TypeContains = "grid", Near = new Vec3(10, 0, 0), Radius = 50, Limit = 5, IncludeComponents = true };
        var req = JsonRpcRequest.Create(1, Methods.EntitiesQuery, query);

        var back = JsonSerializer.Deserialize<JsonRpcRequest>(JsonSerializer.Serialize(req, Json.Options), Json.Options)!;

        Assert.Equal(Methods.EntitiesQuery, back.Method);
        Assert.Equal(query, back.ParamsAs<EntitiesQueryParams>());
    }

    [Fact]
    public void Missing_params_give_defaults()
    {
        var req = JsonSerializer.Deserialize<JsonRpcRequest>("""{"jsonrpc":"2.0","id":"a","method":"entities.query"}""", Json.Options)!;
        var p = req.ParamsAs<EntitiesQueryParams>();
        Assert.Equal(200, p.Limit);
        Assert.Null(p.Near);
        Assert.Equal("a", req.Id!.Value.GetString()); // string ids survive
    }

    [Fact]
    public void Ok_response_round_trips_result()
    {
        var result = new TeleportResult { Ok = true, Before = new Vec3(0, 0, 0), After = new Vec3(100, 5, -20), Entity = "Character" };
        var resp = JsonRpcResponse.Ok(JsonSerializer.SerializeToElement(3), result);

        var back = JsonSerializer.Deserialize<JsonRpcResponse>(JsonSerializer.Serialize(resp, Json.Options), Json.Options)!;

        Assert.Null(back.Error);
        Assert.Equal(result, back.ResultAs<TeleportResult>());
    }

    [Fact]
    public void Error_response_round_trips_and_has_no_result()
    {
        var resp = JsonRpcResponse.Fail(null, ErrorCodes.NoWorldLoaded, "No world loaded.");
        string json = JsonSerializer.Serialize(resp, Json.Options);

        Assert.DoesNotContain("\"result\"", json);
        var back = JsonSerializer.Deserialize<JsonRpcResponse>(json, Json.Options)!;
        Assert.Equal(ErrorCodes.NoWorldLoaded, back.Error!.Code);
        Assert.Equal("No world loaded.", back.Error.Message);
    }

    [Fact]
    public void Entities_result_round_trips()
    {
        var result = new EntitiesQueryResult
        {
            Session = "server",
            TotalMatched = 2,
            Entities =
            {
                new EntityInfo { Id = "12:3", TypeName = "CubeGrid", DisplayName = "Rover", Position = new Vec3(1, 2, 3), Distance = 4.5 },
                new EntityInfo { Id = "40:1", TypeName = "Character", Position = new Vec3(-1, 0, 9), Components = ["CharacterComponent"] },
            },
        };
        var back = JsonRpcResponse.Ok(null, result).ResultAs<EntitiesQueryResult>()!;

        Assert.Equal(2, back.Entities.Count);
        Assert.Equal(result.Entities[0], back.Entities[0]);
        Assert.Equal(["CharacterComponent"], back.Entities[1].Components!);
    }

    [Theory]
    [InlineData("1,2,3", 1, 2, 3)]
    [InlineData(" -1.5 , 0 ,1e3", -1.5, 0, 1000)]
    public void Vec3_parses_invariant(string s, double x, double y, double z) =>
        Assert.Equal(new Vec3(x, y, z), Vec3.Parse(s));

    [Fact]
    public void Vec3_rejects_wrong_arity() => Assert.Throws<FormatException>(() => Vec3.Parse("1,2"));

    [Fact]
    public void Endpoint_file_write_read_and_owned_delete()
    {
        string path = Path.Combine(Path.GetTempPath(), $"se2tf-{Guid.NewGuid():N}", "agent.json");
        var info = new EndpointInfo { Port = 27081, Token = "abc", Pid = 4242, GameVersion = "1.2.3.4", StartedAt = DateTimeOffset.UnixEpoch };
        try
        {
            EndpointFile.Write(info, path);
            Assert.Equal(info, EndpointFile.TryRead(path));
            Assert.Equal(new Uri("http://127.0.0.1:27081/rpc"), EndpointFile.TryRead(path)!.RpcUri);

            EndpointFile.DeleteIfOwned(pid: 1, path); // someone else's file: kept
            Assert.True(File.Exists(path));
            EndpointFile.DeleteIfOwned(pid: 4242, path);
            Assert.False(File.Exists(path));
            Assert.Null(EndpointFile.TryRead(path));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }
}
