using System;
using System.Net;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using BoardX.Core;
using HMUI;

namespace BoardX;

internal sealed class ReplayVerification
{
    private readonly MethodInfo _send;
    private readonly MethodInfo _join;
    private readonly PropertyInfo _status;
    private readonly PropertyInfo _result;
    private readonly FieldInfo _info;
    private readonly FieldInfo _player, _hash, _difficulty, _mode;
    private readonly object _navigator;
    private readonly MethodInfo _navigate;
    private readonly ConstructorInfo _createPlayer;
    private readonly FieldInfo _playerId, _playerName;

    internal ReplayVerification(Type replay, Type request, MethodInfo send, object navigator, MethodInfo navigate, Type player)
    {
        _send = send;
        _join = request.GetMethod("Join")!;
        _status = request.GetProperty("RequestStatusCode")!;
        _result = request.GetProperty("Result")!;
        _info = RequireField(replay, "info");
        _player = RequireField(_info.FieldType, "playerID");
        _hash = RequireField(_info.FieldType, "hash");
        _difficulty = RequireField(_info.FieldType, "difficulty");
        _mode = RequireField(_info.FieldType, "mode");
        _navigator = navigator;
        _navigate = navigate;
        _createPlayer = player.GetConstructor(Type.EmptyTypes) ?? throw new MissingMethodException(player.FullName, ".ctor");
        _playerId = RequireField(player, "id");
        _playerName = RequireField(player, "name");
    }

    internal async Task<string?> CheckAsync(ScoreRow row, MapContext map, FlowCoordinator? coordinator, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var request = _send.Invoke(null, new object[] { row.BeatLeaderReplayUri!.AbsoluteUri, token });
        using var owned = (IDisposable?)request ?? throw new InvalidOperationException("Missing replay request.");
        await (Task)_join.Invoke(request, null)!;
        token.ThrowIfCancellationRequested();
        if (_status.GetValue(request) is not HttpStatusCode status) return "Replay download failed";
        if (status == HttpStatusCode.NotFound || status == HttpStatusCode.Gone) return null;
        if ((int)status < 200 || (int)status >= 300)
            return "Replay download failed";
        var replay = _result.GetValue(request);
        var info = replay == null ? null : _info.GetValue(replay);
        if (info == null) return "Replay data unavailable";
        var matches = string.Equals(_player.GetValue(info) as string, row.Player.ProfileId, StringComparison.Ordinal)
            && string.Equals(_hash.GetValue(info) as string, map.Hash, StringComparison.OrdinalIgnoreCase)
            && string.Equals(_difficulty.GetValue(info) as string, map.Difficulty, StringComparison.Ordinal)
            && string.Equals(_mode.GetValue(info) as string, map.Mode, StringComparison.Ordinal);
        if (!matches) return "Replay player or map differs";
        if (coordinator == null) return "Replay player and map verified";
        var player = _createPlayer.Invoke(null);
        _playerId.SetValue(player, row.Player.ProfileId);
        _playerName.SetValue(player, row.Name);
        token.ThrowIfCancellationRequested();
        await (Task)_navigate.Invoke(_navigator, new[] { (object)coordinator, replay!, player, true })!;
        return "Replay handed to BeatLeader";
    }

    private static FieldInfo RequireField(Type type, string name) => type.GetField(name, BindingFlags.Public | BindingFlags.Instance)
        ?? throw new MissingFieldException(type.FullName, name);
}
