using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Globalization;
using System.Threading;

try
{
    // Win7 控制台对 UTF-8 支持较差，优先使用系统代码页避免启动乱码。
    var osv = Environment.OSVersion.Version;
    bool isWin7OrOlder = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
        && (osv.Major < 6 || (osv.Major == 6 && osv.Minor <= 1));
    if (isWin7OrOlder)
    {
        var legacy = Encoding.GetEncoding(936); // GBK
        Console.OutputEncoding = legacy;
        Console.InputEncoding = legacy;
    }
    else
    {
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        Console.OutputEncoding = utf8;
        Console.InputEncoding = utf8;
    }
}
catch
{
    Console.OutputEncoding = Encoding.UTF8;
}

var game = new MahjongGame();
game.Run();

class MahjongGame
{
    private readonly List<Player> _players = new();
    private readonly Random _random = new();
    private bool _exit;
    private int _lastFrameLength;
    private int _lastFrameLines;
    private string _lastFrameCache = string.Empty;
    private string _lastGameFrameCache = string.Empty;
    private readonly Random _privacyRandom = new();
    private bool _ansiEnabled = true;
    private bool _privacyOverlayEnabled;
    private bool _privacyOverlayThreadRunning;
    private bool _privacyOverlayFrameInitialized;
    private int _privacyOverlayWidth = -1;
    private int _privacyOverlayHeight = -1;
    private long _privacyOverlayLastTick;
    private readonly Queue<string> _privacyOverlayLines = new();
    private Thread? _privacyOverlayThread;
    private readonly object _renderSync = new();
    private int _lastWindowWidth;
    private int _lastWindowHeight;
    private string? _lastDiscardTile;
    private int _lastDiscardPlayer = -1;
    private int _prevDiscardPlayer = -1;
    private readonly Dictionary<int, bool> _showLastDiscardHighlightByViewer = new();
    private readonly Dictionary<int, string?> _lastDrawnTileByPlayer = new();
    private readonly Dictionary<int, int> _lastDrawnIndexByPlayer = new();
    private readonly Dictionary<int, int> _cursorByPlayer = new();
    private HashSet<string>? _highlightClaimTiles;
    private HashSet<int>? _claimSelectedIndices;
    private int? _claimingPlayerIndex;
    private bool _isDealing;
    private bool _isMoveMode;
    private int? _moveIndex;
    private int? _movingPlayerIndex;
    private int? _currentTurnIndex;
    private readonly Dictionary<int, bool> _readyByPlayer = new();
    private bool _gangClaimed;
    private string? _lastClaimLabel;
    private bool _goMenuAfterRound;
    private int _dealerIndex;
    private List<string>? _lastSettlementLines;
    private int[]? _lastSettlementDeltas;
    private bool _playerBroke;
    private bool _lanHostMode;
    private bool _forceAllAi;
    private bool _useSymbolTiles;
    private int _flowerTileCount = 4;
    private double _aiExtraDelaySeconds;
    private int _localPlayerIndex = 3;
    private string _localPlayerName = "玩家";
    private readonly Dictionary<int, ClientConnection> _remoteClients = new();
    private readonly HashSet<int> _offlinePlayers = new();
    private readonly Dictionary<IPAddress, int> _seatByAddress = new();
    private readonly Dictionary<int, string> _playerNames = new();
    private readonly HashSet<int> _meldHighlighted = new();
    private int _globalPlayCounter;
    private readonly Dictionary<int, int> _lastPlayCounterByViewer = new();
    private readonly Dictionary<int, int> _meldEventCounterByOwner = new();
    private readonly Dictionary<int, HashSet<string>> _pendingClaimTilesByPlayer = new();
    private readonly Dictionary<int, int> _lastFrameLinesByClient = new();
    private TcpListener? _hostListener;
    private Thread? _hostAcceptThread;
    private Thread? _broadcastThread;
    private bool _hosting;
    private const int LanPort = 2014;
    private const string OnlineServerIp = "59.110.40.184";
    private const int OnlineServerPort = 6012;
    private bool _onlineHostMode;
    private int? _onlineSelectedIndex;
    private int _onlineLocalHandCount;
    private bool _onlineLocalHandCustomized;
    private TcpClient? _onlineServerClient;
    private StreamReader? _onlineServerReader;
    private StreamWriter? _onlineServerWriter;
    private OnlineSession? _onlineSession;
    private readonly JsonSerializerOptions _onlineJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        TypeInfoResolver = NetJsonContext.Default
    };
    private bool _onlineGameFrameInitialized;
    private string? _lastServerStatus;
    // Incoming message queues for online-forwarded inputs (seat -> queue of messages)
    private readonly Dictionary<int, Queue<string>> _onlineInputQueue = new();
    private readonly HashSet<int> _onlineJoinedSeats = new();
    private static readonly string[] _privacyCodeLines =
    {
        "using System.Net.Sockets;",
        "using System.Text.Json;",
        "class MahjongGame",
        "public void Run()",
        "if (Console.IsInputRedirected)",
        "_ansiEnabled = TryEnableAnsi();",
        "TryMaximizeWindow();",
        "while (!_exit)",
        "ShowTitle();",
        "StartRound();",
        "RunOnlineMenu();",
        "private void RenderForPlayer(int playerIndex, Player human, int cursor, int? selected, string? status)",
        "string frame = BuildFrame(human, cursor, selected, status);",
        "WriteFrame(frame);",
        "private string BuildFrame(Player human, int cursor = -1, int? selected = null, string? status = null)",
        "DrawOtherSeatBlock(sb, label, playerIndex, handCount, discards, melds, highlight, discardHighlight);",
        "DrawPlayerBlock(sb, labelWithName, human, humanIndex, cursor, selected, discardHighlight);",
        "private bool TryReadKey(out ConsoleKeyInfo key)",
        "key = Console.ReadKey(true);",
        "if (key.Key == ConsoleKey.W)",
        "ShowPrivacyOverlay();",
        "private static string TrimToVisibleWidth(string text, int width)",
        "private void SendRawLine(StreamWriter writer, string msg, TcpClient? client = null)",
        "var bytes = Encoding.UTF8.GetBytes(msg + \"\\r\\n\");",
        "JsonSerializer.Deserialize<NetState>(payload, _onlineJsonOptions);",
        "private void ApplyNetState(NetState state)",
        "_currentTurnIndex = state.CurrentTurnIndex;",
        "private bool CanWin(List<string> hand)",
        "private bool TryMelds(Dictionary<string, int> tiles, int wild)",
        "return TryMelds(new Dictionary<string, int>(tiles), wild - need);"
    };
    // write debug log next to application executable (program root)
    private readonly string _debugLogPath = Path.Combine(AppContext.BaseDirectory, "xhmj_online_debug.log");

    public void Run()
    {
        if (Console.IsInputRedirected)
        {
            Console.WriteLine("当前环境不支持按键交互，请在标准控制台窗口运行（不要重定向输入）。");
            return;
        }

        _ansiEnabled = TryEnableAnsi();

        TryMaximizeWindow();
        Console.CursorVisible = false;
        StartPrivacyOverlayLoop();

        try
        {
            while (!_exit)
            {
                ShowTitle();
                if (!TryReadKey(out var key)) break;
                if (key.Key == ConsoleKey.D1 || key.Key == ConsoleKey.NumPad1)
                {
                    StartRound();
                }
                else if (key.Key == ConsoleKey.D2 || key.Key == ConsoleKey.NumPad2)
                {
                    RunLanMenu();
                }
                else if (key.Key == ConsoleKey.D3 || key.Key == ConsoleKey.NumPad3)
                {
                    RunOnlineMenu();
                }
                else if (key.Key == ConsoleKey.D4 || key.Key == ConsoleKey.NumPad4)
                {
                    ShowSettings();
                }
                else if (key.Key == ConsoleKey.D5 || key.Key == ConsoleKey.NumPad5)
                {
                    ShowHelp();
                }
                else if (key.Key == ConsoleKey.Escape || key.Key == ConsoleKey.Q)
                {
                    _exit = true;
                }
            }
        }
        finally
        {
            StopPrivacyOverlayLoop();
        }
    }

    private List<string> BuildMeldDisplay(Player owner, int ownerIndex, int viewerIndex)
    {
        if (owner.Melds.Count == 0) return owner.Melds;

        var result = new List<string>(owner.Melds.Count);
        bool highlight = false;
        if (_meldHighlighted.Contains(ownerIndex))
        {
            // highlight is visible to this viewer if they haven't played since the meld event
            if (_meldEventCounterByOwner.TryGetValue(ownerIndex, out var evt))
            {
                int lastPlay = _lastPlayCounterByViewer.TryGetValue(viewerIndex, out var v) ? v : -1;
                if (lastPlay <= evt) highlight = true;
            }
            else
            {
                highlight = true;
            }
        }
        foreach (var meld in owner.Melds)
        {
            if (meld.StartsWith("暗杠", StringComparison.Ordinal))
            {
                var parts = meld.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                int tileCount = Math.Max(4, parts.Length - 1);
                var display = "暗杠: " + string.Join(' ', Enumerable.Repeat("##", tileCount));
                if (highlight) display = "\u001b[33m" + display + "\u001b[0m";
                result.Add(display);
            }
            else
            {
                // format meld tiles for symbol mode
                var display = meld;
                var parts = meld.Split(':', 2);
                if (parts.Length > 1)
                {
                    var kind = parts[0].Trim();
                    var rest = parts[1].Trim();
                    var tokensList = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(t => t.Trim()).Where(t => t.Length > 0).ToList();
                    // underline the last token (the claimed tile) so it's visually distinct when moved into meld area
                    var formattedTokens = new List<string>();
                    for (int i = 0; i < tokensList.Count; i++)
                    {
                        var tok = FormatTileForDisplay(tokensList[i]);
                        if (i == tokensList.Count - 1)
                        {
                            // underline the claimed tile
                            formattedTokens.Add("\u001b[4m" + tok + "\u001b[0m");
                        }
                        else
                        {
                            formattedTokens.Add(tok);
                        }
                    }
                    display = kind + ": " + string.Join(' ', formattedTokens);
                }
                if (highlight) display = "\u001b[33m" + display + "\u001b[0m";
                result.Add(display);
            }
        }

        return result;
    }

    private bool IsLocalPlayerIndex(int playerIndex) => !_lanHostMode || playerIndex == _localPlayerIndex;

    private string FormatSeatLabel(int viewerIndex, int targetIndex)
    {
        var label = GetSeatName(viewerIndex, targetIndex);
        if (_offlinePlayers.Contains(targetIndex))
        {
            return $"\u001b[38;5;208m{label}\u001b[0m";
        }
        return label;
    }

    private string FormatSeatLabelWithSuffix(int viewerIndex, int targetIndex, string suffix)
        => $"{FormatSeatLabel(viewerIndex, targetIndex)}{suffix}";

    private string FormatSeatLabelWithName(int viewerIndex, int targetIndex)
    {
        var label = FormatSeatLabel(viewerIndex, targetIndex);
        string? name = null;
        if (_lanHostMode)
        {
            if (targetIndex != viewerIndex && _playerNames.TryGetValue(targetIndex, out var lanName))
            {
                name = lanName;
            }
        }
        else if (targetIndex >= 0 && targetIndex < _players.Count && _players[targetIndex].IsHuman)
        {
            name = _players[targetIndex].Name;
        }

        var resultLabel = label;
        bool isSeatAlias = string.Equals(name, "玩家", StringComparison.Ordinal)
            || string.Equals(name, "右家", StringComparison.Ordinal)
            || string.Equals(name, "对家", StringComparison.Ordinal)
            || string.Equals(name, "左家", StringComparison.Ordinal);
        if (!string.IsNullOrWhiteSpace(name)
            && !isSeatAlias
            && !string.Equals(name, GetSeatName(viewerIndex, targetIndex), StringComparison.Ordinal))
        {
            resultLabel = $"{label}({name})";
        }
        if (_offlinePlayers.Contains(targetIndex)) resultLabel += "[离线]";
        return resultLabel;
    }

    private bool TryReadKeyForPlayer(int playerIndex, out ConsoleKeyInfo key)
    {
        if (IsLocalPlayerIndex(playerIndex))
        {
            return TryReadKey(out key);
        }
        // First check queued online-forwarded KEY messages for this seat.
        while (true)
        {
                string? queued = null;
                bool hasNonKeyCommand = false;
            lock (_onlineInputQueue)
            {
                if (_onlineInputQueue.TryGetValue(playerIndex, out var q) && q.Count > 0)
                {
                    var peek = q.Peek();
                    if (!string.IsNullOrEmpty(peek) && peek.StartsWith("KEY|", StringComparison.Ordinal))
                    {
                        queued = q.Dequeue();
                    }
                        else
                        {
                            hasNonKeyCommand = true;
                        }
                }
            }

                if (hasNonKeyCommand)
                {
                    // Let HumanTurn loop process queued explicit commands (DISCARD/GANG/MOVE/FACEDOWN)
                    // instead of blocking here forever waiting for KEY.
                    key = new ConsoleKeyInfo('\0', ConsoleKey.NoName, false, false, false);
                    return true;
                }

            if (queued != null)
            {
                var parts = queued.Split('|');
                if (parts.Length > 1 && int.TryParse(parts[1], out var keyValue))
                {
                    key = new ConsoleKeyInfo('\0', (ConsoleKey)keyValue, false, false, false);
                    return true;
                }
            }
            break;
        }

        if (_remoteClients.TryGetValue(playerIndex, out var client))
        {
            client.SendLine("INPUT");
            while (true)
            {
                if (!client.TryReadLineWithTimeout(30, out var line))
                {
                    HandleRemoteDisconnect(playerIndex);
                    break;
                }

                if (line != null && line.StartsWith("KEY|", StringComparison.Ordinal))
                {
                    var parts = line.Split('|');
                    if (parts.Length > 1 && int.TryParse(parts[1], out var keyValue))
                    {
                        key = new ConsoleKeyInfo('\0', (ConsoleKey)keyValue, false, false, false);
                        return true;
                    }
                }

                if (TryReadKeyNonBlocking(out var localKey) && localKey.Key == ConsoleKey.W)
                {
                    ShowPrivacyOverlay();
                }
                if (_exit) break;
            }
        }

        // Online host path: seat is remote internet player and there is no LAN socket.
        if (_onlineHostMode && IsOnlineSeatJoined(playerIndex))
        {
            try
            {
                if (_onlineServerWriter != null)
                {
                    SendRawLine(_onlineServerWriter, $"TO|{playerIndex}|INPUT", _onlineServerClient);
                }
            }
            catch { }

            while (true)
            {
                string? queued = null;
                bool hasNonKeyCommand = false;
                lock (_onlineInputQueue)
                {
                    if (_onlineInputQueue.TryGetValue(playerIndex, out var q) && q.Count > 0)
                    {
                        var peek = q.Peek();
                        if (!string.IsNullOrEmpty(peek) && peek.StartsWith("KEY|", StringComparison.Ordinal))
                        {
                            queued = q.Dequeue();
                        }
                        else
                        {
                            hasNonKeyCommand = true;
                        }
                    }
                }

                if (hasNonKeyCommand)
                {
                    key = new ConsoleKeyInfo('\0', ConsoleKey.NoName, false, false, false);
                    return true;
                }

                if (queued != null)
                {
                    var parts = queued.Split('|');
                    if (parts.Length > 1 && int.TryParse(parts[1], out var keyValue))
                    {
                        key = new ConsoleKeyInfo('\0', (ConsoleKey)keyValue, false, false, false);
                        return true;
                    }
                }

                if (TryReadKeyNonBlocking(out var localKey) && localKey.Key == ConsoleKey.W)
                {
                    ShowPrivacyOverlay();
                }
                if (_exit) break;
                Thread.Sleep(30);
            }
        }

        key = default;
        return false;
    }

    private bool TryPeekOnlineInput(int playerIndex, out string? line)
    {
        lock (_onlineInputQueue)
        {
            if (_onlineInputQueue.TryGetValue(playerIndex, out var q) && q.Count > 0)
            {
                line = q.Peek();
                return true;
            }
        }
        line = null;
        return false;
    }

    private bool IsOnlineSeatJoined(int seat)
    {
        lock (_onlineInputQueue)
        {
            return _onlineJoinedSeats.Contains(seat);
        }
    }

    private List<int> GetOnlineJoinedSeatSnapshot()
    {
        lock (_onlineInputQueue)
        {
            return _onlineJoinedSeats.ToList();
        }
    }

    private void SendOnlineFrameToSeat(int seat, string frame, bool clear = false)
    {
        if (!_onlineHostMode || _onlineServerWriter == null || seat == _localPlayerIndex) return;
        try
        {
            var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(frame));
            var kind = clear ? "FRAME_CLEAR" : "FRAME";
            SendRawLine(_onlineServerWriter, $"TO|{seat}|{kind}|{payload}", _onlineServerClient);
        }
        catch { }
    }

    private void SendOnlineFrameToJoinedSeats(Func<int, string> frameFactory, bool clear = false)
    {
        if (!_onlineHostMode || _onlineServerWriter == null) return;
        foreach (var seat in GetOnlineJoinedSeatSnapshot())
        {
            SendOnlineFrameToSeat(seat, frameFactory(seat), clear);
        }
    }

    private bool TryDequeueOnlineInput(int playerIndex, out string? line)
    {
        lock (_onlineInputQueue)
        {
            if (_onlineInputQueue.TryGetValue(playerIndex, out var q) && q.Count > 0)
            {
                line = q.Dequeue();
                return true;
            }
        }
        line = null;
        return false;
    }

    private void RenderForPlayer(int playerIndex, Player human, int cursor, int? selected, string? status, int? actingIndex = null)
    {
        int effectiveActor = actingIndex ?? playerIndex;
        string? viewStatus = FormatStatusForViewer(playerIndex, effectiveActor, status);
        string frame = BuildFrame(human, cursor, selected, viewStatus);

        if (IsLocalPlayerIndex(playerIndex))
        {
            WriteFrame(frame);
        }
        else if (_remoteClients.TryGetValue(playerIndex, out var client))
        {
            try
            {
                // reduce flicker on clients (especially Win10) by avoiding explicit clears; rely on
                // per-frame overwrite in WriteFrame to clean trailing lines.
                client.SendFrame(frame);
            }
            catch
            {
                HandleRemoteDisconnect(playerIndex);
            }
            if (_localPlayerIndex >= 0 && _localPlayerIndex < _players.Count)
            {
                WriteFrame(BuildFrame(_players[_localPlayerIndex], -1, null, FormatStatusForViewer(_localPlayerIndex, effectiveActor, status)));
            }
        }
        else if (_onlineHostMode && IsOnlineSeatJoined(playerIndex))
        {
            // Online-host remote seats are not in _remoteClients, so they must receive
            // their own prompt/update frame here. Otherwise the join client UI can appear
            // stuck (e.g. cursor movement not visually updating during INPUT loops).
            SendOnlineFrameToSeat(playerIndex, frame);
        }

        if (_lanHostMode)
        {
            BroadcastFrames(playerIndex, effectiveActor, status);
        }
    }

    private void BroadcastFrames(int? excludeIndex, int actingIndex, string? status)
    {
        foreach (var kvp in _remoteClients)
        {
            if (excludeIndex.HasValue && kvp.Key == excludeIndex.Value) continue;
            if (kvp.Key < 0 || kvp.Key >= _players.Count) continue;
            try
            {
                var frame = BuildFrame(_players[kvp.Key], -1, null, FormatStatusForViewer(kvp.Key, actingIndex, status));
                kvp.Value.SendFrame(frame);
            }
            catch
            {
                HandleRemoteDisconnect(kvp.Key);
            }
        }

        // Also send per-seat targeted frames to online server (so remote internet clients
        // receive seat-relative frames). Server will forward the TO|<seat>|... payload
        // only to the specified seat.
        if (_onlineHostMode && _onlineServerWriter != null && _players.Count > 0)
        {
            for (int seat = 0; seat < _players.Count; seat++)
            {
                if (excludeIndex.HasValue && seat == excludeIndex.Value) continue;
                if (seat == _localPlayerIndex) continue;
                try
                {
                    var frame = BuildFrame(_players[seat], -1, null, FormatStatusForViewer(seat, actingIndex, status));
                    var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(frame));
                    SendRawLine(_onlineServerWriter, $"TO|{seat}|FRAME|{payload}", _onlineServerClient);
                }
                catch { }
            }
        }
    }

    private string? FormatStatusForViewer(int viewerIndex, int actingIndex, string? status)
    {
        if (string.IsNullOrEmpty(status)) return status;
        int currentIndex = actingIndex;

        if (_claimingPlayerIndex.HasValue && _claimingPlayerIndex.Value == currentIndex && viewerIndex != currentIndex)
        {
            return $"{FormatSeatLabel(viewerIndex, currentIndex)} 思考中...";
        }

        if (status.Contains("开局准备", StringComparison.Ordinal) || status.Contains("抓牌中", StringComparison.Ordinal))
        {
            return status;
        }

        if (viewerIndex == currentIndex)
        {
            return status;
        }

        if (status.Contains("思考中", StringComparison.Ordinal) ||
            status.StartsWith("轮到你", StringComparison.Ordinal) ||
            status.StartsWith("可以胡牌", StringComparison.Ordinal) ||
            status.StartsWith("已吃/碰/杠", StringComparison.Ordinal) ||
            status.StartsWith("移动模式", StringComparison.Ordinal) ||
            status.Contains("可胡", StringComparison.Ordinal) ||
            status.Contains("吃(", StringComparison.Ordinal) ||
            status.Contains("碰(", StringComparison.Ordinal) ||
            status.Contains("杠(", StringComparison.Ordinal) ||
            status.Contains("按空格过", StringComparison.Ordinal) ||
            status.Contains("已吃", StringComparison.Ordinal) ||
            status.Contains("已碰", StringComparison.Ordinal) ||
            status.Contains("明杠", StringComparison.Ordinal) ||
            status.Contains("请出一张牌", StringComparison.Ordinal))
        {
            return $"{FormatSeatLabel(viewerIndex, currentIndex)} 思考中...";
        }

        return status;
    }

    private string? BuildOnlineStatus(int viewerIndex, string? serverStatus)
    {
        if (string.IsNullOrEmpty(serverStatus)) serverStatus = string.Empty;

        if (_isDealing ||
            serverStatus.StartsWith("DICE_", StringComparison.Ordinal) ||
            serverStatus.Contains("抓牌中", StringComparison.Ordinal) ||
            serverStatus.Contains("开局准备", StringComparison.Ordinal) ||
            serverStatus.Contains("游戏开始", StringComparison.Ordinal) ||
            serverStatus.Contains("游戏结束", StringComparison.Ordinal))
        {
            int actingIndex = _currentTurnIndex ?? viewerIndex;
            return FormatStatusForViewer(viewerIndex, actingIndex, serverStatus);
        }

        if (_players.Count == 0) return serverStatus;

        int inferred = _currentTurnIndex ?? -1;
        if (inferred < 0)
        {
            for (int i = 0; i < _players.Count; i++)
            {
                if (_players[i].Hand.Count % 3 == 2)
                {
                    inferred = i;
                    break;
                }
            }
        }
        int activeIndex = inferred >= 0 ? inferred : viewerIndex;

        if (viewerIndex != _localPlayerIndex || activeIndex != _localPlayerIndex)
        {
            return FormatStatusForViewer(viewerIndex, activeIndex, serverStatus);
        }

        int cursor = _cursorByPlayer.TryGetValue(viewerIndex, out var c) ? c : 0;
        cursor = Math.Clamp(cursor, 0, Math.Max(0, _players[viewerIndex].Hand.Count - 1));

        string status = "轮到你出牌";
        if (CanWin(_players[viewerIndex].Hand))
        {
            status = "可以胡牌，按 H 胡牌";
        }

        if (_lastDiscardTile != null && _lastDiscardPlayer >= 0 && _lastDiscardPlayer != _localPlayerIndex)
        {
            var opts = BuildClaimOptions(_players[viewerIndex], viewerIndex, _lastDiscardTile);
            if (opts.Count > 0)
            {
                var parts = new List<string>();
                if (CanWinWithAddedTile(_players[viewerIndex].Hand, _lastDiscardTile)) parts.Add("可胡(H)");
                if (opts.Contains(ClaimType.Chi)) parts.Add("吃(C)");
                if (opts.Contains(ClaimType.Peng)) parts.Add("碰(P)");
                if (opts.Contains(ClaimType.Gang)) parts.Add("杠(G)");
                parts.Add("空格过");
                return string.Join(' ', parts);
            }
        }

        if (_isMoveMode)
        {
            status = "移动模式：左右移动，按下键放下";
        }

        if (cursor >= 0 && cursor < _players[viewerIndex].Hand.Count)
        {
            var gangTile = _players[viewerIndex].Hand[cursor];
            if (CanSelfGang(_players[viewerIndex], gangTile))
            {
                status = status == "轮到你出牌" ? "可以杠，按 G 杠" : $"{status}，按 G 杠";
            }
        }

        return status;
    }

    private static string GetSeatName(int viewerIndex, int targetIndex)
    {
        if (viewerIndex == targetIndex) return "玩家";
        if ((viewerIndex + 1) % 4 == targetIndex) return "右家";
        if ((viewerIndex + 2) % 4 == targetIndex) return "对家";
        return "左家";
    }

    private void BroadcastLine(string line)
    {
        foreach (var client in _remoteClients.Values)
        {
            client.SendLine(line);
        }
        // If hosting an online room, forward line to online server so it can be relayed
        if (_onlineHostMode && _onlineServerWriter != null && _onlineServerClient != null)
        {
            SendRawLine(_onlineServerWriter, line, _onlineServerClient);
        }
    }

    private void HandleRemoteDisconnect(int playerIndex)
    {
        if (_remoteClients.Remove(playerIndex, out var connection))
        {
            connection.Close();
        }

        _offlinePlayers.Add(playerIndex);
        // remove cached frame info for this client
        _lastFrameLinesByClient.Remove(playerIndex);
        _playerNames.Remove(playerIndex);
        if (playerIndex >= 0 && playerIndex < _players.Count)
        {
            _players[playerIndex].IsHuman = false;
        }
    }

    private void SendClearToClients()
    {
        if (!_lanHostMode) return;
        foreach (var client in _remoteClients.Values)
        {
            client.SendLine("CLEAR");
        }
        if (_onlineHostMode && _onlineServerWriter != null && _onlineServerClient != null)
        {
            SendRawLine(_onlineServerWriter, "CLEAR", _onlineServerClient);
        }
    }

    private string BuildFrame(Player human, int cursor = -1, int? selected = null, string? status = null)
    {
        int humanIndex = _players.IndexOf(human);
        if (humanIndex < 0) humanIndex = _localPlayerIndex;
        // if caller didn't provide a cursor, use stored per-player cursor (set after deal / draws)
        if (cursor == -1 && _cursorByPlayer.TryGetValue(humanIndex, out var stored)) cursor = stored;
        int rightIndex = (humanIndex + 1) % _players.Count;
        int acrossIndex = (humanIndex + 2) % _players.Count;
        int leftIndex = (humanIndex + 3) % _players.Count;

        var right = _players[rightIndex];
        var across = _players[acrossIndex];
        var left = _players[leftIndex];

        var sb = new StringBuilder();
        bool rightReady = !_isDealing && _readyByPlayer.TryGetValue(rightIndex, out var rightReadyValue) && rightReadyValue;
        bool acrossReady = !_isDealing && _readyByPlayer.TryGetValue(acrossIndex, out var acrossReadyValue) && acrossReadyValue;
        bool leftReady = !_isDealing && _readyByPlayer.TryGetValue(leftIndex, out var leftReadyValue) && leftReadyValue;

        const string separator = "---------------------------------------------------------------------------";
        // Right player block
        DrawOtherSeatBlock(sb, FormatSeatLabelWithName(humanIndex, rightIndex), rightIndex, right.Hand.Count, right.Discards, BuildMeldDisplay(right, rightIndex, humanIndex), rightReady, GetDiscardHighlightColor(humanIndex, rightIndex));
        sb.AppendLine();
        // Across player block
        DrawOtherSeatBlock(sb, FormatSeatLabelWithName(humanIndex, acrossIndex), acrossIndex, across.Hand.Count, across.Discards, BuildMeldDisplay(across, acrossIndex, humanIndex), acrossReady, GetDiscardHighlightColor(humanIndex, acrossIndex));
        sb.AppendLine();
        // Left player block
        DrawOtherSeatBlock(sb, FormatSeatLabelWithName(humanIndex, leftIndex), leftIndex, left.Hand.Count, left.Discards, BuildMeldDisplay(left, leftIndex, humanIndex), leftReady, GetDiscardHighlightColor(humanIndex, leftIndex));
        sb.AppendLine();
        // Local player block
        DrawPlayerBlock(sb, FormatSeatLabelWithName(humanIndex, humanIndex), human, humanIndex, cursor, selected, GetDiscardHighlightColor(humanIndex, humanIndex));
        string rightLabel = FormatSeatLabelWithName(humanIndex, rightIndex);
        string acrossLabel = FormatSeatLabelWithName(humanIndex, acrossIndex);
        string leftLabel = FormatSeatLabelWithName(humanIndex, leftIndex);
        string selfLabel = FormatSeatLabelWithName(humanIndex, humanIndex);
        sb.AppendLine(separator);
        sb.AppendLine();
        sb.AppendLine($"资金： {rightLabel} {right.Money}元 | {acrossLabel} {across.Money}元 | {leftLabel} {left.Money}元 | {selfLabel} {human.Money}元");
        sb.AppendLine();
        if (!string.IsNullOrEmpty(status)) sb.AppendLine($"【消息】{status}");

        return sb.ToString();
    }

    private string BuildOnlineDicePromptFrame(int viewerIndex)
    {
        if (viewerIndex == _localPlayerIndex && _localPlayerIndex == 3)
        {
            return "按空格摇色子，点数最高者为庄（如有并列需重摇）\nESC 返回菜单";
        }
        return "等待庄给出指令。\nESC 返回菜单";
    }

    private bool TryBuildOnlineDiceFrame(string? status, int viewerIndex, out string? frame)
    {
        frame = null;
        if (string.IsNullOrEmpty(status)) return false;
        if (status.StartsWith("DICE_PROMPT", StringComparison.Ordinal))
        {
            frame = BuildOnlineDicePromptFrame(viewerIndex);
            return true;
        }
        if (status.StartsWith("DICE_RESULT|", StringComparison.Ordinal))
        {
            var parts = status.Split('|');
            if (parts.Length < 4) return false;
            bool isTie = parts[1] == "1";
            var rolls = parts[2].Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(v => int.TryParse(v, out var n) ? n : 1)
                .ToArray();
            var winners = parts[3].Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(v => int.TryParse(v, out var n) ? n : -1)
                .Where(v => v >= 0)
                .ToList();
            if (rolls.Length != _players.Count)
            {
                Array.Resize(ref rolls, _players.Count);
            }
            bool isHostView = _localPlayerIndex == 3;
            frame = BuildDiceResultFrame(viewerIndex, rolls, winners, isTie, isHostView);
            return true;
        }
        return false;
    }

    private void HandleMultipleWins(List<int> winnerIndices, int shooterIndex)
    {
        // Multiple winners (一炮多响) — shooter pays each winner separately. Apply gang and dealer multipliers.
        const int baseMoney = 1;
        var deltas = new int[_players.Count];
        bool shooterIsDealer = shooterIndex == _dealerIndex;

        foreach (var w in winnerIndices)
        {
            bool winnerIsDealer = w == _dealerIndex;
            int gangCount = _players[w].Melds.Count(m => m.Contains("杠"));

            for (int i = 0; i < _players.Count; i++)
            {
                if (i == w) continue;

                int amount = i == shooterIndex ? baseMoney * 2 : baseMoney; // 点炮者2倍，其它输家1倍
                if (winnerIsDealer || (i == shooterIndex && shooterIsDealer)) amount *= 2; // 庄家相关倍数
                if (gangCount > 0) amount *= (1 << gangCount); // 有杠翻倍

                deltas[i] -= amount;
                deltas[w] += amount;
            }
        }

        // Apply deltas
        _lastSettlementDeltas = deltas;
        _lastSettlementLines = new List<string>();
        _playerBroke = false;
        for (int i = 0; i < _players.Count; i++)
        {
            if (deltas[i] != 0)
            {
                string sign = deltas[i] >= 0 ? "+" : string.Empty;
                _lastSettlementLines.Add($"{_players[i].Name} {sign}{deltas[i]}元");
            }
            _players[i].Money += deltas[i];
        }

        // If non-human bots go broke, restore them similarly to AdjustMoney
        for (int i = 0; i < _players.Count; i++)
        {
            if (!_players[i].IsHuman && _players[i].Money <= 0)
            {
                _players[i].Money = 50;
                _lastSettlementLines.Add($"{_players[i].Name} 贷款恢复到50元");
            }
            if (_players[i].IsHuman && _players[i].Money <= 0) _playerBroke = true;
        }

        // Render settlement frames
        var localFrame = BuildMultiWinFrame(_localPlayerIndex, winnerIndices, shooterIndex);
        ResetFrame(clearConsole: true);
        WriteFrame(localFrame);

        if (_lanHostMode)
        {
            foreach (var client in _remoteClients)
            {
                try
                {
                    var clientFrame = BuildMultiWinFrame(client.Key, winnerIndices, shooterIndex);
                    client.Value.SendFrame(clientFrame);
                }
                catch
                {
                    HandleRemoteDisconnect(client.Key);
                }
            }

            if (_onlineHostMode)
            {
                SendOnlineFrameToJoinedSeats(seat => BuildMultiWinFrame(seat, winnerIndices, shooterIndex), clear: true);
            }
        }

        WaitNextRound();
    }

    private string BuildMultiWinFrame(int viewerIndex, List<int> winnerIndices, int shooterIndex)
    {
        var sb = new StringBuilder();
        // Header listing all winners
        var winnerLabels = winnerIndices.Select(w => FormatSeatLabelWithName(viewerIndex, w)).ToList();
        sb.AppendLine($"【{string.Join("、", winnerLabels)}】胡牌！");
        if (shooterIndex >= 0 && shooterIndex < _players.Count && _lastDiscardTile != null)
        {
            sb.AppendLine($"【{FormatSeatLabelWithName(viewerIndex, shooterIndex)}】打出 \u001b[31m【{_lastDiscardTile}】\u001b[0m 点炮。\n");
        }

        sb.AppendLine("--------------------------------------------");
        sb.AppendLine();

        for (int i = 0; i < _players.Count; i++)
        {
            var label = FormatSeatLabelWithName(viewerIndex, i);
            var tiles = new List<string>(_players[i].Hand);
            string? highlightTile = null;
            if (winnerIndices.Contains(i) && shooterIndex >= 0 && _lastDiscardTile != null)
            {
                tiles.Add(_lastDiscardTile);
                highlightTile = _lastDiscardTile;
            }
            var display = BuildHandDisplay(tiles, highlightTile);
            sb.Append($"{label}：{display}");

            if (_players[i].Melds.Count > 0)
            {
                sb.Append("  ");
                var meldParts = new List<string>();
                foreach (var meld in _players[i].Melds)
                {
                    var parts = meld.Split(':', 2);
                    var kind = parts.Length > 0 ? parts[0].Trim() : "";
                    var rest = parts.Length > 1 ? parts[1].Trim() : "";
                    var tokens = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(t => t.Trim()).Where(t => t.Length > 0).ToList();
                    if (tokens.Count == 0) continue;
                    string kindShort = kind.Split(' ')[0];
                    var wrapped = string.Join(' ', tokens.Select(t => "[" + FormatTileForDisplay(t) + "]"));
                    meldParts.Add($"【{kindShort}】: {wrapped}");
                }
                if (meldParts.Count > 0) sb.Append(string.Join(' ', meldParts));
            }

            sb.AppendLine();
        }

        sb.AppendLine();

        if (_lastSettlementDeltas != null && _lastSettlementDeltas.Length == _players.Count)
        {
            var settlement = new StringBuilder();
            for (int i = 0; i < _players.Count; i++)
            {
                if (i > 0) settlement.Append("  ");
                string sign = _lastSettlementDeltas[i] >= 0 ? "+" : string.Empty;
                settlement.Append($"{FormatSeatLabelWithName(viewerIndex, i)}：{sign}{_lastSettlementDeltas[i]}元");
            }
            sb.AppendLine(settlement.ToString());
        }

        if (_playerBroke)
        {
            sb.AppendLine();
            sb.AppendLine("玩家资金已为 0，按空格返回主界面");
        }

        sb.AppendLine();
        sb.AppendLine(_playerBroke ? "按空格返回主界面" : "按任意键继续，ESC 返回菜单");
        return sb.ToString();
    }

    private void ClearInputBuffer()
    {
        try
        {
            while (Console.KeyAvailable)
            {
                Console.ReadKey(true);
            }
        }
        catch
        {
        }
    }

    private void ClearLastDrawnMarker(int playerIndex)
    {
        _lastDrawnTileByPlayer[playerIndex] = null;
        _lastDrawnIndexByPlayer.Remove(playerIndex);
    }

    private void ResetFrameOnNewDiscardLine(Player player)
    {
        if (player.Discards.Count > 12 && player.Discards.Count % 12 == 1)
        {
            ResetFrame(clearConsole: true);
        }
    }

    private void RemoveLastDiscardFromShooter()
    {
        if (_lastDiscardTile == null) return;
        if (_lastDiscardPlayer < 0 || _lastDiscardPlayer >= _players.Count) return;
        var discards = _players[_lastDiscardPlayer].Discards;
        for (int i = discards.Count - 1; i >= 0; i--)
        {
            if (discards[i] == _lastDiscardTile)
            {
                discards.RemoveAt(i);
                break;
            }
        }
    }

    private static void EnsureFaceDownSize(Player player)
    {
        while (player.FaceDown.Count < player.Hand.Count)
        {
            player.FaceDown.Add(false);
        }
    }

    private static List<string> BuildAllTileTypes()
    {
        var tiles = new List<string>();
        foreach (var kv in Player.NumberMap)
        {
            foreach (var suit in Player.SuitOrder)
            {
                tiles.Add(kv.Key + suit);
            }
        }

        string[] winds = { "东", "南", "西", "北" };
        foreach (var w in winds) tiles.Add(w + "风");
        tiles.AddRange(new[] { "中", "发", "白" });
        tiles.AddRange(Player.Flowers);
        return tiles;
    }

    private bool IsReadyHand(List<string> hand)
    {
        foreach (var tile in BuildAllTileTypes())
        {
            if (CanWinWithAddedTile(hand, tile)) return true;
        }
        return false;
    }

    private void UpdateReadyStatus(int playerIndex)
    {
        if (playerIndex < 0 || playerIndex >= _players.Count) return;
        var hand = _players[playerIndex].Hand;
        // If hand count is not in the pre-draw state (i.e., after drawing), temporarily remove the last drawn tile
        if (hand.Count % 3 == 2)
        {
            var temp = new List<string>(hand);
            if (_lastDrawnIndexByPlayer.TryGetValue(playerIndex, out var lastIndex) && lastIndex >= 0 && lastIndex < temp.Count)
            {
                temp.RemoveAt(lastIndex);
            }
            else if (temp.Count > 0)
            {
                // fallback: treat the rightmost tile as the last drawn when index not tracked
                temp.RemoveAt(temp.Count - 1);
            }
            _readyByPlayer[playerIndex] = IsReadyHand(temp);
        }
        else
        {
            _readyByPlayer[playerIndex] = IsReadyHand(hand);
        }
    }

    private bool ResolveDiscardClaims(int current, List<string> deck, ref bool backToMenu, out int actingIndex, out bool claimed)
    {
        actingIndex = current;
        claimed = false;

        if (_lastDiscardTile == null || _lastDiscardPlayer < 0) return false;

        string tile = _lastDiscardTile;
        int shooter = _lastDiscardPlayer;
        var order = new List<int>();
        for (int i = 1; i < _players.Count; i++)
        {
            order.Add((shooter + i) % _players.Count);
        }

        // build pending claim highlight tiles for each player so their hand shows sky-blue hints
        _pendingClaimTilesByPlayer.Clear();
        foreach (var idx in order)
        {
            var p = _players[idx];
            var opts = BuildClaimOptions(p, idx, tile);
            if (opts.Count > 0)
            {
                _pendingClaimTilesByPlayer[idx] = BuildClaimHighlightTiles(p, tile, opts);
            }
        }

        // Collect all players that can win on this discard — support 一炮多响 (double/triple ron)
        var ronCandidates = new List<int>();
        foreach (var idx in order)
        {
            var p = _players[idx];
            if (CanWinWithAddedTile(p.Hand, tile)) ronCandidates.Add(idx);
        }

        if (ronCandidates.Count > 0)
        {
            var winners = new List<int>();
            foreach (var idx in ronCandidates)
            {
                var p = _players[idx];
                if (!p.IsHuman)
                {
                    // AI auto-win
                    winners.Add(idx);
                    continue;
                }

                var ronResult = HandleRonClaim(p, idx);
                if (ronResult == ClaimResult.Hu)
                {
                    winners.Add(idx);
                    continue;
                }
                if (ronResult == ClaimResult.BackToMenu)
                {
                    backToMenu = true;
                    return true;
                }
                // Pass -> do nothing
            }

            if (winners.Count > 0)
            {
                if (winners.Count == 1)
                {
                    // Single winner -> use standard settlement (shooter pays 2x, others 1x)
                    HandleWin(_players[winners[0]], false);
                }
                else
                {
                    // Multiple winners, settle all at once
                    HandleMultipleWins(winners, shooter);
                }
                return true;
            }
        }

        bool anyPengGang = order.Any(i => CanGang(_players[i].Hand, tile) || CanPeng(_players[i].Hand, tile));
        if (anyPengGang)
        {
            foreach (var idx in order)
            {
                var p = _players[idx];
                bool canGang = CanGang(p.Hand, tile);
                bool canPeng = CanPeng(p.Hand, tile);
                if (!canGang && !canPeng) continue;

                if (!p.IsHuman)
                {
                    // Small delay so human players notice the AI reacting to the discard
                    RenderForPlayer(_localPlayerIndex, _players[_localPlayerIndex], -1, null, $"{p.Name} 思考中...", idx);
                    Thread.Sleep(2000);

                    if (canGang && TryGang(p, tile))
                    {
                        _lastClaimLabel = "明杠，请出牌";
                        _lastDiscardTile = null;
                        _lastDiscardPlayer = -1;
            _prevDiscardPlayer = -1;
                        ClearLastDrawnMarker(idx);
                        _meldHighlighted.Add(idx);
                        _gangClaimed = true;
                        UpdateReadyStatus(idx);
                        actingIndex = idx;
                        claimed = true;
                        return false;
                    }
                    if (canPeng && TryPeng(p, tile))
                    {
                        _lastClaimLabel = "已碰，请出一张牌";
                        _lastDiscardTile = null;
                        _lastDiscardPlayer = -1;
                    _prevDiscardPlayer = -1;
                        ClearLastDrawnMarker(idx);
                        _meldHighlighted.Add(idx);
                        UpdateReadyStatus(idx);
                        actingIndex = idx;
                        claimed = true;
                        return false;
                    }
                    continue;
                }

                var claimResult = HandlePengGangClaim(p, idx, canGang, canPeng);
                if (claimResult == ClaimResult.Claimed)
                {
                    actingIndex = idx;
                    claimed = true;
                    return false;
                }
                if (claimResult == ClaimResult.BackToMenu)
                {
                    backToMenu = true;
                    return true;
                }
            }
        }

        int chiIndex = (shooter + 1) % _players.Count;
        if (CanChi(_players[chiIndex].Hand, tile))
        {
            var p = _players[chiIndex];
            if (!p.IsHuman)
            {
                // Small delay so humans can perceive the AI claim
                RenderForPlayer(_localPlayerIndex, _players[_localPlayerIndex], -1, null, $"{p.Name} 思考中...", chiIndex);
                Thread.Sleep(2000);

                if (TryChi(p, tile))
                {
                    _lastClaimLabel = "已吃牌，请选择出一张牌";
                    _lastDiscardTile = null;
                    _lastDiscardPlayer = -1;
                    _prevDiscardPlayer = -1;
                    ClearLastDrawnMarker(chiIndex);
                    _meldHighlighted.Add(chiIndex);
                    UpdateReadyStatus(chiIndex);
                    actingIndex = chiIndex;
                    claimed = true;
                    return false;
                }
            }
            else
            {
                var claimResult = HandleChiClaim(p, chiIndex, tile);
                if (claimResult == ClaimResult.Claimed)
                {
                    actingIndex = chiIndex;
                    claimed = true;
                    _pendingClaimTilesByPlayer.Remove(chiIndex);
                    return false;
                }
                if (claimResult == ClaimResult.BackToMenu)
                {
                    backToMenu = true;
                    return true;
                }
            }
        }
        
        // clear pending highlights for all when no claim
        _lastDiscardTile = null;
        _lastClaimLabel = null;
        _pendingClaimTilesByPlayer.Clear();
        return false;
    }

    private ClaimResult HandleRonClaim(Player player, int currentIndex)
    {
        while (true)
        {
            RenderForPlayer(currentIndex, player, 0, null, "可胡(H) 空格过，ESC 返回菜单", currentIndex);
            if (!TryReadKeyForPlayer(currentIndex, out var key)) return ClaimResult.BackToMenu;
            if (key.Key == ConsoleKey.NoName)
            {
                _pendingClaimTilesByPlayer.Remove(currentIndex);
                return ClaimResult.Pass;
            }
            if (key.Key == ConsoleKey.Escape) return ClaimResult.BackToMenu;
            if (key.Key == ConsoleKey.H) return ClaimResult.Hu;
            if (key.Key == ConsoleKey.Spacebar)
            {
                // player passed on ron -> remove their pending claim highlight so their view reverts
                _pendingClaimTilesByPlayer.Remove(currentIndex);
                return ClaimResult.Pass;
            }
        }
    }

    private ClaimResult HandlePengGangClaim(Player player, int currentIndex, bool canGang, bool canPeng)
    {
        while (true)
        {
            var msg = new StringBuilder();
            if (canPeng) msg.Append("碰(P) ");
            if (canGang) msg.Append("杠(G) ");
            msg.Append("空格过，ESC 返回菜单");
            RenderForPlayer(currentIndex, player, 0, null, msg.ToString(), currentIndex);

            if (!TryReadKeyForPlayer(currentIndex, out var key)) return ClaimResult.BackToMenu;
            if (key.Key == ConsoleKey.NoName)
            {
                _pendingClaimTilesByPlayer.Remove(currentIndex);
                return ClaimResult.Pass;
            }
            if (key.Key == ConsoleKey.Escape) return ClaimResult.BackToMenu;
            if (key.Key == ConsoleKey.Spacebar)
            {
                // player passed on peng/gang -> remove their pending claim highlight so their view reverts
                _pendingClaimTilesByPlayer.Remove(currentIndex);
                return ClaimResult.Pass;
            }

            if (key.Key == ConsoleKey.G && canGang)
            {
                if (TryGang(player, _lastDiscardTile!))
                {
                    _lastClaimLabel = "明杠，请出牌";
                    _lastDiscardTile = null;
                    _lastDiscardPlayer = -1;
                    _prevDiscardPlayer = -1;
                    ClearLastDrawnMarker(currentIndex);
                    _meldHighlighted.Add(currentIndex);
                    _gangClaimed = true;
                    UpdateReadyStatus(currentIndex);
                    return ClaimResult.Claimed;
                }
            }
            if (key.Key == ConsoleKey.P && canPeng)
            {
                if (TryPeng(player, _lastDiscardTile!))
                {
                    _lastClaimLabel = "已碰，请出一张牌";
                    _lastDiscardTile = null;
                    _lastDiscardPlayer = -1;
                    _prevDiscardPlayer = -1;
                    ClearLastDrawnMarker(currentIndex);
                    _meldHighlighted.Add(currentIndex);
                    UpdateReadyStatus(currentIndex);
                    return ClaimResult.Claimed;
                }
            }
        }
    }

    private ClaimResult HandleChiClaim(Player player, int currentIndex, string tile)
    {
        _highlightClaimTiles = BuildClaimHighlightTiles(player, tile, new List<ClaimType> { ClaimType.Chi });
        _claimSelectedIndices = new HashSet<int>();
        _claimingPlayerIndex = currentIndex;
        int cursor = 0;
        while (true)
        {
            RenderForPlayer(currentIndex, player, cursor, null, "吃(C) 空格过，ESC 返回菜单", currentIndex);

            if (!TryReadKeyForPlayer(currentIndex, out var key))
            {
                _highlightClaimTiles = null;
                _claimSelectedIndices = null;
                _claimingPlayerIndex = null;
                return ClaimResult.BackToMenu;
            }
            if (key.Key == ConsoleKey.NoName)
            {
                _pendingClaimTilesByPlayer.Remove(currentIndex);
                _highlightClaimTiles = null;
                _claimSelectedIndices = null;
                _claimingPlayerIndex = null;
                return ClaimResult.Pass;
            }
            if (key.Key == ConsoleKey.Escape)
            {
                _highlightClaimTiles = null;
                _claimSelectedIndices = null;
                _claimingPlayerIndex = null;
                return ClaimResult.BackToMenu;
            }
            if (key.Key == ConsoleKey.LeftArrow)
            {
                if (player.Hand.Count > 0)
                {
                    cursor = (cursor - 1 + player.Hand.Count) % player.Hand.Count;
                }
                continue;
            }
            if (key.Key == ConsoleKey.RightArrow)
            {
                if (player.Hand.Count > 0)
                {
                    cursor = (cursor + 1) % player.Hand.Count;
                }
                continue;
            }
            if (key.Key == ConsoleKey.UpArrow)
            {
                if (_highlightClaimTiles != null && cursor >= 0 && cursor < player.Hand.Count)
                {
                    var handTile = player.Hand[cursor];
                    if (_highlightClaimTiles.Contains(handTile) && _claimSelectedIndices != null)
                    {
                        if (_claimSelectedIndices.Contains(cursor)) _claimSelectedIndices.Remove(cursor);
                        else if (_claimSelectedIndices.Count < 2) _claimSelectedIndices.Add(cursor);
                    }
                }
                continue;
            }
            if (key.Key == ConsoleKey.C)
            {
                if (_claimSelectedIndices != null && _claimSelectedIndices.Count == 2)
                {
                    var selected = _claimSelectedIndices.Select(i => player.Hand[i]).ToList();
                    if (TryChiSelected(player, tile, selected[0], selected[1]))
                    {
                        _lastClaimLabel = "已吃牌，请选择出一张牌";
                        _lastDiscardTile = null;
                        _lastDiscardPlayer = -1;
                        _prevDiscardPlayer = -1;
                        ClearLastDrawnMarker(currentIndex);
                        _meldHighlighted.Add(currentIndex);
                        _highlightClaimTiles = null;
                        _claimSelectedIndices = null;
                        _claimingPlayerIndex = null;
                        UpdateReadyStatus(currentIndex);
                        return ClaimResult.Claimed;
                    }
                }
                if (TryChi(player, tile))
                {
                    _lastClaimLabel = "已吃牌，请选择出一张牌";
                    _lastDiscardTile = null;
                    _lastDiscardPlayer = -1;
                    _prevDiscardPlayer = -1;
                    ClearLastDrawnMarker(currentIndex);
                    _meldHighlighted.Add(currentIndex);
                    _highlightClaimTiles = null;
                    _claimSelectedIndices = null;
                    _claimingPlayerIndex = null;
                    UpdateReadyStatus(currentIndex);
                    return ClaimResult.Claimed;
                }
            }
            if (key.Key == ConsoleKey.Spacebar)
            {
                // player passed on chi -> remove pending claim so their discard highlight reverts
                _pendingClaimTilesByPlayer.Remove(currentIndex);
                _highlightClaimTiles = null;
                _claimSelectedIndices = null;
                _claimingPlayerIndex = null;
                return ClaimResult.Pass;
            }
        }
    }

    private bool TryGetConsoleDimensions(out int width, out int height)
    {
        try
        {
            width = Console.WindowWidth;
            height = Console.WindowHeight;
            return true;
        }
        catch (IOException)
        {
            width = Math.Max(1, Console.BufferWidth);
            height = Math.Max(1, Console.BufferHeight);
            return false;
        }
    }

    private void ShowTitle()
    {
        var sb = new StringBuilder();
        sb.AppendLine("======================");
        sb.AppendLine("     小哈麻将 v1.0");
        sb.AppendLine("======================");
        sb.AppendLine();
        sb.AppendLine("输入1. 开始游戏");
        sb.AppendLine();
        sb.AppendLine("输入2. 局域网模式");
        sb.AppendLine();
        sb.AppendLine("输入3. 联网模式");
        sb.AppendLine();
        sb.AppendLine("输入4. 设置");
        sb.AppendLine();
        sb.AppendLine("输入5. 说明");
        sb.AppendLine();
        sb.AppendLine("ESC / Q 退出");
        sb.AppendLine();
        sb.AppendLine("（输入命令请切换英文输入法）");
        sb.AppendLine();
        sb.Append("请选择：");
        ResetFrame(clearConsole: true);
        WriteFrame(sb.ToString());
    }

    private void ShowHelp()
    {
        Console.Clear();
        ResetFrame();
        Console.WriteLine("======================");
        Console.WriteLine("          说明");
        Console.WriteLine("======================");
        Console.WriteLine();
        Console.WriteLine("规则：");
        Console.WriteLine("1.目前仅支持普通胡法和7对。");
        Console.WriteLine("2.庄家输赢2倍，闲输赢1倍，点炮再乘2倍。");
        Console.WriteLine();
        Console.WriteLine("基础操作：");
        Console.WriteLine("- 左右键移动光标");
        Console.WriteLine("- 空格 选择/出牌");
        Console.WriteLine("- 下键 扣牌/放下");
        Console.WriteLine("- 上键 进入移动模式（左右移动，按下键放下）");
        Console.WriteLine();
        Console.WriteLine("吃碰杠/胡：");
        Console.WriteLine("- 吃(C)、碰(P)、杠(G)、胡(H)");
        Console.WriteLine("- 可吃时用左右键选牌，按上键选择两张，按 C 吃。");
        Console.WriteLine("- 空格 过牌，ESC 返回菜单");
        Console.WriteLine("- W 隐私遮罩（任意界面可开/关）");
        Console.WriteLine();
        Console.WriteLine("-v1.0 作者：张圣洁 于2026年春节制作");
        Console.WriteLine("特别感谢：小哈、艾军");
        Console.WriteLine();
        Console.WriteLine("按任意键返回");
        TryReadKey(out _);
    }

    private void ShowSettings()
    {
        while (true)
        {
            Console.Clear();
            ResetFrame();
            Console.WriteLine("======================");
            Console.WriteLine("          设置");
            Console.WriteLine("======================");
            Console.WriteLine();
            Console.WriteLine($"1. 显示模式: {( _useSymbolTiles ? "符号" : "文字")} (按 1 切换)");
            Console.WriteLine($"2. AI 出牌额外延迟（秒）：{_aiExtraDelaySeconds:F1} (按 2 修改)");
            Console.WriteLine($"3. ANSI 输出（颜色/清屏）：{(_ansiEnabled ? "已启用" : "已禁用")} (按 3 切换)");
            Console.WriteLine($"4. 花牌数量：{_flowerTileCount} (按 4 修改，0-8)");
            Console.WriteLine();
            Console.WriteLine("按 ESC 返回");

            if (!TryReadKey(out var key)) break;
            if (key.Key == ConsoleKey.Escape) break;
            if (key.Key == ConsoleKey.D1 || key.Key == ConsoleKey.NumPad1)
            {
                _useSymbolTiles = !_useSymbolTiles;
            }
            else if (key.Key == ConsoleKey.D2 || key.Key == ConsoleKey.NumPad2)
            {
                Console.WriteLine();
                Console.Write("请输入额外秒数（可为小数，回车确认）：");
                try
                {
                    var input = Console.ReadLine();
                    if (double.TryParse(input, out var val))
                    {
                        _aiExtraDelaySeconds = Math.Max(0.0, val);
                        // If host, broadcast new AI delay to connected clients so they follow host setting
                        if (_lanHostMode)
                        {
                            BroadcastLine($"AI_DELAY|{_aiExtraDelaySeconds.ToString(CultureInfo.InvariantCulture)}");
                        }
                    }

                }
                catch { }
            }
            else if (key.Key == ConsoleKey.D3 || key.Key == ConsoleKey.NumPad3)
            {
                // Toggle ANSI support at runtime. This affects color and the preferred clear method.
                _ansiEnabled = !_ansiEnabled;
                // Force a clean redraw so the change takes effect immediately
                ResetFrame(clearConsole: true);
                ShowStatus(_ansiEnabled ? "ANSI 已启用" : "ANSI 已禁用");
                // small pause so user sees the confirmation
                Thread.Sleep(600);
            }
            else if (key.Key == ConsoleKey.D4 || key.Key == ConsoleKey.NumPad4)
            {
                Console.WriteLine();
                Console.Write("请输入花牌数量（0-8，回车确认）：");
                try
                {
                    var input = Console.ReadLine();
                    if (int.TryParse(input, out var n))
                    {
                        _flowerTileCount = Math.Clamp(n, 0, 8);
                    }
                }
                catch { }
            }
        }
    }

    private void RunLanMenu()
    {
        Console.Clear();
        ResetFrame();
        Console.WriteLine("======================");
        Console.WriteLine("     局域网模式");
        Console.WriteLine("======================");
        Console.WriteLine();
        Console.WriteLine("输入1. 作为房主");
        Console.WriteLine("输入2. 搜索并加入");
        Console.WriteLine();
        Console.WriteLine("ESC 返回");
        Console.WriteLine();
        Console.Write("请选择：");

        if (!TryReadKey(out var key)) return;
        if (key.Key == ConsoleKey.D1 || key.Key == ConsoleKey.NumPad1)
        {
            _localPlayerName = PromptPlayerName();
            RunLanHost();
        }
        else if (key.Key == ConsoleKey.D2 || key.Key == ConsoleKey.NumPad2)
        {
            _localPlayerName = PromptPlayerName();
            RunLanClient();
        }
    }

    private void RunOnlineMenu()
    {
        Console.Clear();
        ResetFrame();
        Console.WriteLine("======================");
        Console.WriteLine("     联网模式");
        Console.WriteLine("======================");
        Console.WriteLine();
        Console.WriteLine("输入1. 作为房主");
        Console.WriteLine("输入2. 加入房间");
        Console.WriteLine();
        Console.WriteLine("ESC 返回");
        Console.WriteLine();
        Console.Write("请选择：");

        if (!TryReadKey(out var key)) return;
        if (key.Key == ConsoleKey.D1 || key.Key == ConsoleKey.NumPad1)
        {
            _localPlayerName = PromptPlayerName();
            var roomName = PromptRoomName();
            if (!string.IsNullOrWhiteSpace(roomName))
            {
                RunOnlineHost(roomName);
            }
        }
        else if (key.Key == ConsoleKey.D2 || key.Key == ConsoleKey.NumPad2)
        {
            _localPlayerName = PromptPlayerName();
            RunOnlineClient();
        }
    }

    private string PromptPlayerName()
    {
        Console.WriteLine();
        Console.Write("请输入名称：");
        var name = Console.ReadLine();
        if (string.IsNullOrWhiteSpace(name)) return "玩家";
        return name.Trim();
    }

    private string PromptRoomName()
    {
        Console.WriteLine();
        Console.Write("请输入房间名称：");
        var name = Console.ReadLine();
        if (string.IsNullOrWhiteSpace(name)) return "";
        return name.Trim();
    }

    private void RunOnlineHost(string roomName)
    {
        RunOnlineSession(roomName, isHost: true);
    }

    private void RunOnlineClient()
    {
        while (true)
        {
            var rooms = GetOnlineRoomList(out var error);
            ResetFrame(clearConsole: true);
            var sb = new StringBuilder();
            sb.AppendLine("======================");
            sb.AppendLine("     房间列表");
            sb.AppendLine("======================");
            sb.AppendLine();
            if (!string.IsNullOrWhiteSpace(error))
            {
                sb.AppendLine($"获取失败：{error}");
                sb.AppendLine();
            }

            if (rooms.Count == 0)
            {
                sb.AppendLine("暂无房间");
            }
            else
            {
                for (int i = 0; i < rooms.Count; i++)
                {
                    sb.AppendLine($"{i + 1}. {rooms[i].Name} ({rooms[i].HostName})");
                }
            }

            sb.AppendLine();
            sb.AppendLine("输入序号加入，R 刷新，ESC 返回");
            WriteFrame(sb.ToString());

            if (!TryReadKey(out var key)) return;
            if (key.Key == ConsoleKey.Escape) return;
            if (key.Key == ConsoleKey.R) continue;

            int index = key.Key switch
            {
                ConsoleKey.D1 or ConsoleKey.NumPad1 => 0,
                ConsoleKey.D2 or ConsoleKey.NumPad2 => 1,
                ConsoleKey.D3 or ConsoleKey.NumPad3 => 2,
                ConsoleKey.D4 or ConsoleKey.NumPad4 => 3,
                ConsoleKey.D5 or ConsoleKey.NumPad5 => 4,
                ConsoleKey.D6 or ConsoleKey.NumPad6 => 5,
                ConsoleKey.D7 or ConsoleKey.NumPad7 => 6,
                ConsoleKey.D8 or ConsoleKey.NumPad8 => 7,
                ConsoleKey.D9 or ConsoleKey.NumPad9 => 8,
                _ => -1
            };

            if (index >= 0 && index < rooms.Count)
            {
                RunOnlineSession(rooms[index].Name, isHost: false);
                return;
            }
        }
    }

    private void RunOnlineSession(string roomName, bool isHost)
    {
        ResetFrame(clearConsole: true);
        WriteFrame("正在连接服务器...\n");
        _onlineGameFrameInitialized = false;
        // Client uses source-generated JSON metadata so publish mode with
        // reflection-disabled serialization can still parse STATE payloads.
        using var client = new TcpClient();
        try
        {
            client.Connect(IPAddress.Parse(OnlineServerIp), OnlineServerPort);
            try
            {
                var localEp = client.Client.LocalEndPoint?.ToString() ?? "?";
                var remoteEp = client.Client.RemoteEndPoint?.ToString() ?? "?";
                AppendDebugLog($"CONN: local={localEp} remote={remoteEp}");
            }
            catch { }
        }
        catch
        {
            WriteFrame("无法连接服务器，按任意键返回\n");
            TryReadKey(out _);
            return;
        }

        // Persist reader/writer to fields so other methods (broadcasts) can forward
        _onlineServerClient = client;
        _onlineServerReader = new StreamReader(client.GetStream(), Encoding.UTF8, leaveOpen: true);
        _onlineServerWriter = new StreamWriter(client.GetStream(), Encoding.UTF8) { AutoFlush = true };
        _onlineSession = new OnlineSession(_onlineServerReader, _onlineServerWriter, isHost, roomName);
        _onlineHostMode = isHost;

        var debugSb = new StringBuilder();

        // If acting as host, start a background listener that consumes server-forwarded
        // messages (including FROM|<seat>|payload) and enqueues them into _onlineInputQueue
        // so the local RunLanHost loop can consume them as if they came from LAN clients.
        Thread? serverListenerThread = null;
        bool serverListenerRunning = false;
        if (isHost)
        {
            serverListenerRunning = true;
            serverListenerThread = new Thread(() =>
            {
                try
                {
                    string? srvLine;
                    while (serverListenerRunning && (srvLine = _onlineServerReader.ReadLine()) != null)
                    {
                        debugSb.AppendLine($"<< SRV: {srvLine}");
                        AppendDebugLog($"<< SRV: {srvLine}");
                        if (srvLine.StartsWith("ROLE|", StringComparison.Ordinal))
                        {
                            if (int.TryParse(srvLine.Split('|')[1], out var idx)) _localPlayerIndex = idx;
                            continue;
                        }
                        if (srvLine.StartsWith("FROM|", StringComparison.Ordinal))
                        {
                            var parts = srvLine.Split('|', 3);
                            if (parts.Length >= 3 && int.TryParse(parts[1], out var seat))
                            {
                                var payload = parts[2];
                                lock (_onlineInputQueue)
                                {
                                    if (!_onlineInputQueue.TryGetValue(seat, out var q)) { q = new Queue<string>(); _onlineInputQueue[seat] = q; }
                                    q.Enqueue(payload);
                                }
                            }
                            continue;
                        }
                        if (srvLine.StartsWith("STATE|", StringComparison.Ordinal))
                        {
                            try
                            {
                                var payload = srvLine.Substring(6);
                                var node = JsonNode.Parse(payload) as JsonObject;
                                if (node != null && node.TryGetPropertyValue("Players", out var playersNode) && playersNode is JsonArray parr)
                                {
                                    lock (_onlineInputQueue)
                                    {
                                        _onlineJoinedSeats.Clear();
                                        for (int i = 0; i < parr.Count; i++)
                                        {
                                            if (parr[i] is not JsonObject pobj) continue;
                                            bool isHuman = false;
                                            if (pobj.TryGetPropertyValue("IsHuman", out var ihNode)) bool.TryParse(ihNode?.ToString(), out isHuman);
                                            string? pname = null;
                                            if (pobj.TryGetPropertyValue("Name", out var pn)) pname = pn?.GetValue<string>();
                                            if (!string.IsNullOrWhiteSpace(pname)) _playerNames[i] = pname!;
                                            if (i != _localPlayerIndex && isHuman)
                                            {
                                                _onlineJoinedSeats.Add(i);
                                            }
                                        }
                                    }
                                }
                            }
                            catch { }
                            continue;
                        }
                        // other message types (ERR/, FRAME/, CLEAR etc) are logged for debugging
                        // and may be handled if needed in future.
                    }
                }
                catch { }
            }) { IsBackground = true };
            serverListenerThread.Start();
        }

        try
        {
            if (isHost)
            {
                // include LAN port when registering as host so server knows how clients can connect
                var msg = $"CREATE|{roomName}|{LanPort}|{_localPlayerName}";
                _onlineServerWriter.WriteLine(msg);
                debugSb.AppendLine($">> SENT: {msg}");
                AppendDebugLog($">> SENT: {msg}");

                // show local lobby and run LAN host loop which will also forward frames/lines
                ResetFrame(clearConsole: true);
                WriteFrame(BuildLobbyFrame(_localPlayerIndex));

                // Run LAN host loop (this blocks until host finishes or cancels)
                RunLanHost();

                // stop background listener after host finishes
                serverListenerRunning = false;
                if (serverListenerThread != null && serverListenerThread.IsAlive)
                {
                    serverListenerThread.Join(200);
                }
            }
            else
            {
                // Non-host: send JOIN and enter the server read loop to drive UI
                var msg = $"JOIN|{roomName}|{_localPlayerName}";
                _onlineServerWriter.WriteLine(msg);
                debugSb.AppendLine($">> SENT: {msg}");
                AppendDebugLog($">> SENT: {msg}");

                // show a simple waiting message while server responds
                ResetFrame(clearConsole: true);
                WriteFrame("已发送建房/加入请求，等待服务器响应...\n");

                string? line;
                try { if (_onlineServerClient != null) _onlineServerClient.ReceiveTimeout = 30; } catch { }
                try { _onlineServerReader.BaseStream.ReadTimeout = 30; } catch { }
                while (true)
                {
                    if (TryReadKeyNonBlocking(out var hotkey) && hotkey.Key == ConsoleKey.W)
                    {
                        ShowPrivacyOverlay();
                    }

                    line = null;
                    try
                    {
                        line = _onlineServerReader.ReadLine();
                    }
                    catch (IOException ex) when (IsReadTimeout(ex))
                    {
                        continue;
                    }

                    if (line == null) break;

                    debugSb.AppendLine($"<< RECV: {line}");
                    AppendDebugLog($"<< RECV: {line}");
                    var dbgLines = debugSb.ToString().Split('\n').Where(s => !string.IsNullOrEmpty(s)).ToList();
                    if (dbgLines.Count > 30)
                    {
                        dbgLines = dbgLines.Skip(dbgLines.Count - 30).ToList();
                        debugSb.Clear();
                        foreach (var dl in dbgLines) debugSb.AppendLine(dl);
                    }

                    if (line == "OK") continue;
                    if (line.StartsWith("ERR|", StringComparison.Ordinal))
                    {
                        ResetFrame(clearConsole: true);
                        WriteFrame($"{line}\n按任意键返回\n");
                        TryReadKey(out _);
                        break;
                    }

                    if (line.StartsWith("ROLE|", StringComparison.Ordinal))
                    {
                        if (int.TryParse(line.Split('|')[1], out var idx))
                        {
                            _localPlayerIndex = idx;
                        }
                        continue;
                    }

                    if (line.StartsWith("STATE|", StringComparison.Ordinal))
                    {
                        var payload = line.Substring(6);
                        try
                        {
                            var state = JsonSerializer.Deserialize<NetState>(payload, _onlineJsonOptions);
                            if (state != null)
                            {
                                _lastServerStatus = state.Status;
                                ApplyNetState(state);
                                if (IsOnlineLobbyState(state))
                                {
                                    ResetFrame(clearConsole: true);
                                    WriteFrame(BuildOnlineLobbyFrame(state, roomName));
                                    _onlineGameFrameInitialized = false;
                                    continue;
                                }
                                if (_players.Count == 0)
                                {
                                    ResetFrame(clearConsole: true);
                                    var wait = new StringBuilder();
                                    wait.AppendLine("房间已创建，等待其他玩家加入...");
                                    if (!string.IsNullOrEmpty(state.Status)) wait.AppendLine(state.Status);
                                    WriteFrame(wait.ToString());
                                    AppendDebugLog("Received STATE with no players; showing waiting message.");
                                    continue;
                                }
                                int viewerIndex = Math.Clamp(_localPlayerIndex, 0, _players.Count - 1);
                                int cursor = _cursorByPlayer.TryGetValue(viewerIndex, out var c) ? c : -1;
                                if (cursor < 0 && _players[viewerIndex].Hand.Count > 0) cursor = 0;
                                string? viewStatus = BuildOnlineStatus(viewerIndex, state.Status);
                                if (!_onlineGameFrameInitialized)
                                {
                                    ResetFrame(clearConsole: true);
                                    _onlineGameFrameInitialized = true;
                                }
                                int? selected = viewerIndex == _localPlayerIndex ? _onlineSelectedIndex : null;
                                WriteFrame(BuildFrame(_players[viewerIndex], cursor, selected, viewStatus));
                            }
                        }
                        catch (Exception ex)
                        {
                            AppendDebugLog("STATE parse failed: " + ex.ToString());

                            // Reflection-based serialization may be disabled in publish mode.
                            // Fallback to JsonNode parse for lobby/game essential fields.
                            try
                            {
                                var node = JsonNode.Parse(payload) as JsonObject;
                                var fallback = new NetState();
                                if (node != null)
                                {
                                    if (node.TryGetPropertyValue("Status", out var s)) fallback.Status = s?.GetValue<string>();
                                    if (node.TryGetPropertyValue("IsDealing", out var d) && bool.TryParse(d?.ToString(), out var isDealing)) fallback.IsDealing = isDealing;
                                    if (node.TryGetPropertyValue("CurrentTurnIndex", out var cti) && int.TryParse(cti?.ToString(), out var turnIdx)) fallback.CurrentTurnIndex = turnIdx;
                                    if (node.TryGetPropertyValue("LastDiscardTile", out var ldt)) fallback.LastDiscardTile = ldt?.GetValue<string>();
                                    if (node.TryGetPropertyValue("LastDiscardPlayer", out var ldp) && int.TryParse(ldp?.ToString(), out var ldpv)) fallback.LastDiscardPlayer = ldpv;
                                    if (node.TryGetPropertyValue("PrevDiscardPlayer", out var pdp) && int.TryParse(pdp?.ToString(), out var pdpv)) fallback.PrevDiscardPlayer = pdpv;

                                    if (node.TryGetPropertyValue("Players", out var playersNode) && playersNode is JsonArray parr)
                                    {
                                        foreach (var pnode in parr)
                                        {
                                            if (pnode is not JsonObject pobj) continue;
                                            var np = new NetPlayer();
                                            if (pobj.TryGetPropertyValue("Name", out var n0)) np.Name = n0?.GetValue<string>() ?? string.Empty;
                                            if (pobj.TryGetPropertyValue("IsHuman", out var n1) && bool.TryParse(n1?.ToString(), out var ih)) np.IsHuman = ih;
                                            if (pobj.TryGetPropertyValue("Money", out var n2) && int.TryParse(n2?.ToString(), out var m)) np.Money = m;
                                            if (pobj.TryGetPropertyValue("HandCount", out var n7) && int.TryParse(n7?.ToString(), out var hc)) np.HandCount = hc;
                                            if (pobj.TryGetPropertyValue("Discards", out var n3) && n3 is JsonArray darr) np.Discards = darr.Select(x => x?.ToString() ?? string.Empty).ToList();
                                            if (pobj.TryGetPropertyValue("Melds", out var n4) && n4 is JsonArray marr) np.Melds = marr.Select(x => x?.ToString() ?? string.Empty).ToList();
                                            if (pobj.TryGetPropertyValue("Hand", out var n5) && n5 is JsonArray harr) np.Hand = harr.Select(x => x?.ToString() ?? string.Empty).ToList();
                                            if (pobj.TryGetPropertyValue("FaceDown", out var n6) && n6 is JsonArray farr) np.FaceDown = farr.Select(x => bool.TryParse(x?.ToString(), out var b) && b).ToList();
                                            fallback.Players.Add(np);
                                        }
                                    }
                                }

                                _lastServerStatus = fallback.Status;
                                ApplyNetState(fallback);
                                if (IsOnlineLobbyState(fallback))
                                {
                                    ResetFrame(clearConsole: true);
                                    WriteFrame(BuildOnlineLobbyFrame(fallback, roomName));
                                    _onlineGameFrameInitialized = false;
                                }
                                else if (_players.Count > 0)
                                {
                                    int viewerIndex = Math.Clamp(_localPlayerIndex, 0, _players.Count - 1);
                                    int cursor = _cursorByPlayer.TryGetValue(viewerIndex, out var c) ? c : -1;
                                    if (cursor < 0 && _players[viewerIndex].Hand.Count > 0) cursor = 0;
                                    string? viewStatus = BuildOnlineStatus(viewerIndex, fallback.Status);
                                    if (!_onlineGameFrameInitialized)
                                    {
                                        ResetFrame(clearConsole: true);
                                        _onlineGameFrameInitialized = true;
                                    }
                                    int? selected = viewerIndex == _localPlayerIndex ? _onlineSelectedIndex : null;
                                    WriteFrame(BuildFrame(_players[viewerIndex], cursor, selected, viewStatus));
                                }
                            }
                            catch (Exception ex2)
                            {
                                AppendDebugLog("STATE fallback parse failed: " + ex2.ToString());
                            }
                        }
                        continue;
                    }

                    if (line == "INPUT")
                    {
                        // Drop buffered stale keys from non-turn periods so delayed inputs
                        // are not replayed when this seat gets INPUT again.
                        ClearInputBuffer();
                        if (!TryReadKey(out var key)) break;
                        const ConsoleKey onlineNoOpKey = ConsoleKey.F12;
                        if (!string.IsNullOrEmpty(_lastServerStatus) && _lastServerStatus.StartsWith("DICE_PROMPT", StringComparison.Ordinal))
                        {
                            if (key.Key == ConsoleKey.Spacebar)
                            {
                                try { SendRawLine(_onlineServerWriter, $"DICE|{(int)ConsoleKey.Spacebar}", _onlineServerClient); } catch { }
                            }
                            else if (key.Key == ConsoleKey.Escape)
                            {
                                try { _onlineServerWriter.WriteLine("CLOSE"); AppendDebugLog(">> SENT: CLOSE"); } catch { }
                            }
                            else
                            {
                                SendRawLine(_onlineServerWriter, $"KEY|{(int)key.Key}", _onlineServerClient);
                            }
                        }
                        else if (!string.IsNullOrEmpty(_lastServerStatus) && _lastServerStatus.StartsWith("DICE_RESULT|", StringComparison.Ordinal))
                        {
                            if (key.Key == ConsoleKey.Spacebar)
                            {
                                SendRawLine(_onlineServerWriter, $"KEY|{(int)ConsoleKey.Spacebar}", _onlineServerClient);
                            }
                            else if (key.Key == ConsoleKey.Escape)
                            {
                                try { _onlineServerWriter.WriteLine("CLOSE"); AppendDebugLog(">> SENT: CLOSE"); } catch { }
                            }
                            else
                            {
                                SendRawLine(_onlineServerWriter, $"KEY|{(int)key.Key}", _onlineServerClient);
                            }
                        }
                        else
                        {
                            int viewerIndex = Math.Clamp(_localPlayerIndex, 0, _players.Count - 1);
                            int count = _players.Count > 0 ? _players[viewerIndex].Hand.Count : 0;
                            int inferred = _currentTurnIndex ?? -1;
                            if (inferred < 0)
                            {
                                for (int i = 0; i < _players.Count; i++)
                                {
                                    if (_players[i].Hand.Count % 3 == 2)
                                    {
                                        inferred = i; break;
                                    }
                                }
                            }
                            bool isDiscardPhase = inferred == _localPlayerIndex && count > 0;
                            bool isClaimPrompt = _lastDiscardTile != null && _lastDiscardPlayer >= 0 && _lastDiscardPlayer != _localPlayerIndex
                                && BuildClaimOptions(_players[viewerIndex], viewerIndex, _lastDiscardTile).Count > 0;

                            if (!isDiscardPhase && isClaimPrompt)
                            {
                                SendRawLine(_onlineServerWriter, $"KEY|{(int)key.Key}", _onlineServerClient);
                                continue;
                            }

                            // In online relay mode, INPUT indicates server is waiting for this client.
                            // If turn inference is temporarily stale, still allow local hand controls.
                            if (!isDiscardPhase && !isClaimPrompt && count > 0)
                            {
                                isDiscardPhase = true;
                            }

                            if (!isDiscardPhase)
                            {
                                SendRawLine(_onlineServerWriter, $"KEY|{(int)key.Key}", _onlineServerClient);
                                continue;
                            }

                            if (count == 0) continue;
                            EnsureFaceDownSize(_players[viewerIndex]);

                            int cursor = _cursorByPlayer.TryGetValue(viewerIndex, out var c) ? c : 0;
                            bool canSelfGang = cursor >= 0 && cursor < _players[viewerIndex].Hand.Count && CanSelfGang(_players[viewerIndex], _players[viewerIndex].Hand[cursor]);

                            if (key.Key == ConsoleKey.G && canSelfGang && !_isMoveMode)
                            {
                                var gangTile = _players[viewerIndex].Hand[cursor];
                                SendRawLine(_onlineServerWriter, $"GANG|{gangTile}", _onlineServerClient);
                                continue;
                            }

                            if (key.Key == ConsoleKey.UpArrow)
                            {
                                if (cursor >= 0 && cursor < _players[viewerIndex].FaceDown.Count && _players[viewerIndex].FaceDown[cursor])
                                {
                                    _players[viewerIndex].FaceDown[cursor] = false; _onlineLocalHandCustomized = true;
                                }
                                else if (!_isMoveMode)
                                {
                                    _isMoveMode = true; _moveIndex = cursor; _movingPlayerIndex = viewerIndex; _onlineSelectedIndex = null;
                                }
                                SendRawLine(_onlineServerWriter, $"KEY|{(int)onlineNoOpKey}", _onlineServerClient);
                            }
                            else if (key.Key == ConsoleKey.LeftArrow)
                            {
                                cursor = (cursor - 1 + count) % count; _cursorByPlayer[viewerIndex] = cursor; SendRawLine(_onlineServerWriter, $"KEY|{(int)ConsoleKey.LeftArrow}", _onlineServerClient);
                            }
                            else if (key.Key == ConsoleKey.RightArrow)
                            {
                                cursor = (cursor + 1) % count; _cursorByPlayer[viewerIndex] = cursor; SendRawLine(_onlineServerWriter, $"KEY|{(int)ConsoleKey.RightArrow}", _onlineServerClient);
                            }
                            else if (key.Key == ConsoleKey.DownArrow)
                            {
                                if (_isMoveMode)
                                {
                                    if (_moveIndex.HasValue && _moveIndex.Value >= 0 && _moveIndex.Value < _players[viewerIndex].Hand.Count)
                                    {
                                        int from = _moveIndex.Value; int to = cursor; var tile = _players[viewerIndex].Hand[from]; bool faceDown = _players[viewerIndex].FaceDown[from]; _players[viewerIndex].Hand.RemoveAt(from); _players[viewerIndex].FaceDown.RemoveAt(from); if (to > from) to--; to = Math.Clamp(to, 0, _players[viewerIndex].Hand.Count); _players[viewerIndex].Hand.Insert(to, tile); _players[viewerIndex].FaceDown.Insert(to, faceDown); _cursorByPlayer[viewerIndex] = to; _onlineLocalHandCustomized = true;
                                    }
                                    _isMoveMode = false; _moveIndex = null; _movingPlayerIndex = null;
                                }
                                else if (_onlineSelectedIndex.HasValue) { _onlineSelectedIndex = null; }
                                else if (cursor >= 0 && cursor < _players[viewerIndex].FaceDown.Count) { _players[viewerIndex].FaceDown[cursor] = true; _onlineLocalHandCustomized = true; }
                                else { _onlineSelectedIndex = null; }
                                SendRawLine(_onlineServerWriter, $"KEY|{(int)onlineNoOpKey}", _onlineServerClient);
                            }
                            else if (key.Key == ConsoleKey.Spacebar)
                            {
                                if (_isMoveMode) { }
                                else if (cursor >= 0 && cursor < _players[viewerIndex].FaceDown.Count && _players[viewerIndex].FaceDown[cursor]) { _players[viewerIndex].FaceDown[cursor] = false; _onlineLocalHandCustomized = true; SendRawLine(_onlineServerWriter, $"KEY|{(int)onlineNoOpKey}", _onlineServerClient); }
                                else if (_onlineSelectedIndex == cursor) { var tile = _players[viewerIndex].Hand[cursor]; SendRawLine(_onlineServerWriter, $"DISCARD|{tile}", _onlineServerClient); _onlineSelectedIndex = null; }
                                else { _onlineSelectedIndex = cursor; SendRawLine(_onlineServerWriter, $"KEY|{(int)onlineNoOpKey}", _onlineServerClient); }
                            }
                            else { SendRawLine(_onlineServerWriter, $"KEY|{(int)key.Key}", _onlineServerClient); continue; }

                            string? viewStatus = BuildOnlineStatus(viewerIndex, _lastServerStatus);
                            if (!_onlineGameFrameInitialized) { ResetFrame(clearConsole: true); _onlineGameFrameInitialized = true; }
                            WriteFrame(BuildFrame(_players[viewerIndex], _cursorByPlayer[viewerIndex], _onlineSelectedIndex, viewStatus));
                        }
                        continue;
                    }

                    if (line == "MENU") { break; }
                    if (line == "CLEAR") { ResetFrame(clearConsole: true); continue; }
                    if (line.StartsWith("FRAME_CLEAR|", StringComparison.Ordinal))
                    {
                        var payload = line.Substring(12);
                        var data = Convert.FromBase64String(payload);
                        var frame = Encoding.UTF8.GetString(data);
                        ResetFrame(clearConsole: true);
                        WriteFrame(frame);
                        continue;
                    }
                    if (line.StartsWith("FRAME|", StringComparison.Ordinal))
                    {
                        var payload = line.Substring(6);
                        var data = Convert.FromBase64String(payload);
                        var frame = Encoding.UTF8.GetString(data);
                        WriteFrame(frame);
                        continue;
                    }
                    if (line.StartsWith("AI_DELAY|", StringComparison.Ordinal))
                    {
                        var s = line.Substring(9);
                        try { if (double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v)) _aiExtraDelaySeconds = Math.Max(0.0, v); } catch { }
                        continue;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            WriteFrame($"客户端连接异常：{ex.Message}\n按任意键返回\n");
            TryReadKey(out _);
        }

        // cleanup
        try { serverListenerRunning = false; } catch { }
        _onlineSession = null;
        CloseOnlineServerConnection();
    }

    private bool TryRegisterOnlineRoom(string roomName, out string? error)
    {
        error = null;
        try
        {
            _onlineServerClient = new TcpClient();
            _onlineServerClient.Connect(IPAddress.Parse(OnlineServerIp), OnlineServerPort);
            var stream = _onlineServerClient.GetStream();
            _onlineServerReader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
            _onlineServerWriter = new StreamWriter(stream, Encoding.UTF8) { AutoFlush = true };
            _onlineServerWriter.WriteLine($"CREATE|{roomName}|{LanPort}|{_localPlayerName}");

            var response = _onlineServerReader.ReadLine();
            if (response == null || !response.StartsWith("OK", StringComparison.Ordinal))
            {
                error = response ?? "服务器无响应";
                CloseOnlineServerConnection();
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            CloseOnlineServerConnection();
            return false;
        }
    }

    private void CloseOnlineServerConnection()
    {
        try { _onlineServerClient?.Close(); } catch { }
        try { _onlineServerReader?.Dispose(); } catch { }
        try { _onlineServerWriter?.Dispose(); } catch { }
        _onlineServerClient = null;
        _onlineServerReader = null;
        _onlineServerWriter = null;
    }

    private bool ShouldWriteDebugLog(string text)
    {
        return true;
    }

    private void AppendDebugLog(string text)
    {
        // 客户端日志已按需求停用。
    }

    private void SendRawLine(StreamWriter writer, string msg, TcpClient? client = null)
    {
        try
        {
            // write directly to underlying stream and flush to minimize buffering/coalescing issues
            var bs = writer.BaseStream;
            var bytes = Encoding.UTF8.GetBytes(msg + "\r\n");
            bs.Write(bytes, 0, bytes.Length);
            bs.Flush();
            try
            {
                if (client != null)
                {
                    var localEp = client.Client.LocalEndPoint?.ToString() ?? "?";
                    var remoteEp = client.Client.RemoteEndPoint?.ToString() ?? "?";
                    AppendDebugLog($">> SENT: {msg} (local={localEp} remote={remoteEp})");
                }
                else
                {
                    AppendDebugLog($">> SENT: {msg}");
                }
            }
            catch { AppendDebugLog($">> SENT: {msg}"); }
        }
        catch (Exception ex)
        {
            AppendDebugLog($">> SEND FAILED: {msg} : {ex.Message}");
        }
    }

    private static bool IsReadTimeout(IOException ex)
    {
        if (ex.InnerException is SocketException se &&
            (se.SocketErrorCode == SocketError.TimedOut || se.SocketErrorCode == SocketError.WouldBlock))
        {
            return true;
        }

        var msg = ex.Message ?? string.Empty;
        return msg.Contains("timed out", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("timeout", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("超时", StringComparison.OrdinalIgnoreCase);
    }

    private void ApplyNetState(NetState state)
    {
        int? localCursor = null;
        if (_localPlayerIndex >= 0 && _cursorByPlayer.TryGetValue(_localPlayerIndex, out var existingCursor))
        {
            localCursor = existingCursor;
        }

        int prevLastDiscardPlayer = _lastDiscardPlayer;

        List<string>? localHandSnapshot = null;
        List<bool>? localFaceDownSnapshot = null;
        string? localLastDrawnTile = null;
        int? localLastDrawnIndex = null;
        if (_localPlayerIndex >= 0 && _localPlayerIndex < _players.Count)
        {
            localHandSnapshot = new List<string>(_players[_localPlayerIndex].Hand);
            localFaceDownSnapshot = new List<bool>(_players[_localPlayerIndex].FaceDown);
        }

        if (_localPlayerIndex >= 0 && _localPlayerIndex < state.Players.Count &&
            state.LastDrawnIndexByPlayer.TryGetValue(_localPlayerIndex, out var serverLastIdx) &&
            serverLastIdx >= 0 && state.Players[_localPlayerIndex].Hand != null &&
            serverLastIdx < state.Players[_localPlayerIndex].Hand.Count)
        {
            localLastDrawnIndex = serverLastIdx;
            localLastDrawnTile = state.Players[_localPlayerIndex].Hand[serverLastIdx];
        }

        // snapshot previous per-player hand/meld counts and last-play counters so we can
        // detect who drew/played/melded since last state — client-side UI decisions
        // (red new-draw, yellow header, meld highlight) are driven locally.
        var prevHandCounts = _players.Select(p => p.Hand.Count).ToList();
        var prevMeldCounts = _players.Select(p => p.Melds.Count).ToList();
        var prevLastPlayCounters = new Dictionary<int, int>(_lastPlayCounterByViewer);
        var prevLastDrawnIndexByPlayer = new Dictionary<int, int>(_lastDrawnIndexByPlayer);
        var prevLastDrawnTileByPlayer = new Dictionary<int, string?>(_lastDrawnTileByPlayer);

        int? prevHandCount = _onlineLocalHandCount;

        _isDealing = state.IsDealing;
        _currentTurnIndex = state.CurrentTurnIndex;
        if (!_currentTurnIndex.HasValue && !string.IsNullOrEmpty(state.Status))
        {
            if (state.Status.StartsWith("轮到你出牌", StringComparison.Ordinal)
                || state.Status.Contains("已吃", StringComparison.Ordinal)
                || state.Status.Contains("已碰", StringComparison.Ordinal)
                || state.Status.Contains("明杠", StringComparison.Ordinal))
            {
                int inferred = -1;
                for (int i = 0; i < state.Players.Count; i++)
                {
                    if (state.Players[i].HandCount % 3 == 2)
                    {
                        inferred = i;
                        break;
                    }
                }
                if (inferred >= 0) _currentTurnIndex = inferred;
            }
        }
        _lastDiscardTile = state.LastDiscardTile;
        _lastDiscardPlayer = state.LastDiscardPlayer;
        _prevDiscardPlayer = state.PrevDiscardPlayer;

        if (_localPlayerIndex >= 0 && _localPlayerIndex < state.Players.Count)
        {
            if (state.IsDealing && state.Players[_localPlayerIndex].HandCount == 0)
            {
                _onlineLocalHandCustomized = false;
            }
        }

        // determine last actor (who just played) by comparing last-play counters
        _showLastDiscardHighlightByViewer.Clear();

        // last-drawn markers are now inferred locally; keep previous unless we detect changes.
        _lastDrawnIndexByPlayer.Clear();
        foreach (var kv in prevLastDrawnIndexByPlayer) _lastDrawnIndexByPlayer[kv.Key] = kv.Value;
        foreach (var kv in state.LastDrawnIndexByPlayer) _lastDrawnIndexByPlayer[kv.Key] = kv.Value;

        // server cursor is ignored for local player; other players' cursors are advisory only
        _cursorByPlayer.Clear();
        foreach (var kv in state.CursorByPlayer)
        {
            if (kv.Key == _localPlayerIndex) continue;
            _cursorByPlayer[kv.Key] = kv.Value;
        }

        if (localCursor.HasValue && _players.Count > 0)
        {
            int localIndex = Math.Clamp(_localPlayerIndex, 0, _players.Count - 1);
            int count = _players[localIndex].Hand.Count;
            if (count > 0)
            {
                _cursorByPlayer[localIndex] = Math.Clamp(localCursor.Value, 0, count - 1);
            }
        }

        _readyByPlayer.Clear();
        foreach (var kv in state.ReadyByPlayer) _readyByPlayer[kv.Key] = kv.Value;

        // server no longer drives meld highlight; we will detect new melds below
        // clear client-side temporary meld highlights only when server indicates settlement or new round
        if (state.IsDealing) _meldHighlighted.Clear();

        _lastPlayCounterByViewer.Clear();
        foreach (var kv in state.LastPlayCounterByViewer) _lastPlayCounterByViewer[kv.Key] = kv.Value;
        // determine highlight for each viewer: keep yellow until that viewer plays
        for (int v = 0; v < state.Players.Count; v++)
        {
            int prevCounter = prevLastPlayCounters.TryGetValue(v, out var pv) ? pv : -1;
            int currCounter = _lastPlayCounterByViewer.TryGetValue(v, out var cv) ? cv : -1;
            if (currCounter > prevCounter)
            {
                _showLastDiscardHighlightByViewer[v] = false;
            }
            else
            {
                _showLastDiscardHighlightByViewer[v] = _lastDiscardPlayer >= 0 && _lastDiscardPlayer != v;
            }
        }

        if (_lastDiscardPlayer >= 0 && _lastDiscardPlayer != prevLastDiscardPlayer)
        {
            for (int v = 0; v < state.Players.Count; v++)
            {
                _showLastDiscardHighlightByViewer[v] = _lastDiscardPlayer != v;
            }
        }

        _meldEventCounterByOwner.Clear();
        foreach (var kv in state.MeldEventCounterByOwner) _meldEventCounterByOwner[kv.Key] = kv.Value;

        // server no longer sends pending claim hints; keep client's existing pending claims
        _pendingClaimTilesByPlayer.Clear();
        foreach (var kv in state.PendingClaimTilesByPlayer) _pendingClaimTilesByPlayer[kv.Key] = kv.Value.ToHashSet();

        _highlightClaimTiles = state.HighlightClaimTiles?.ToHashSet();
        _claimSelectedIndices = state.ClaimSelectedIndices?.ToHashSet();
        _claimingPlayerIndex = state.ClaimingPlayerIndex;

        _players.Clear();
        for (int i = 0; i < state.Players.Count; i++)
        {
            var p = state.Players[i];
            var player = new Player(p.Name, p.IsHuman) { Money = p.Money };
            player.Discards.AddRange(p.Discards);
            player.Melds.AddRange(p.Melds);
                if (p.Hand != null)
            {
                if (i == _localPlayerIndex && localHandSnapshot != null)
                {
                    if (!_onlineLocalHandCustomized && (!state.IsDealing || p.Hand.Count >= 13))
                    {
                        player.Hand.AddRange(p.Hand);
                        if (p.FaceDown != null) player.FaceDown.AddRange(p.FaceDown);
                    }
                    else
                    {
                        var (hand, faceDown) = ReconcileLocalHand(localHandSnapshot, localFaceDownSnapshot, p.Hand);
                        player.Hand.AddRange(hand);
                        player.FaceDown.AddRange(faceDown);
                    }
                }
                else
                {
                    player.Hand.AddRange(p.Hand);
                    if (p.FaceDown != null) player.FaceDown.AddRange(p.FaceDown);
                }

                    if (i == _localPlayerIndex && !_onlineLocalHandCustomized)
                    {
                        SortHandWithFaceDown(player);
                    }
            }
            else
            {
                for (int h = 0; h < p.HandCount; h++) player.Hand.Add(string.Empty);
            }
            _players.Add(player);
        }

        // After rebuilding players, infer which players drew a tile (hand count changed)
        bool isDealPhase = state.IsDealing
            || (!string.IsNullOrEmpty(state.Status)
                && (state.Status.Contains("开局准备", StringComparison.Ordinal)
                    || state.Status.Contains("抓牌中", StringComparison.Ordinal)));

        if (isDealPhase)
        {
            _lastDrawnIndexByPlayer.Clear();
            _lastDrawnTileByPlayer.Clear();
        }

        for (int i = 0; i < _players.Count; i++)
        {
            int prevCount = i < prevHandCounts.Count ? prevHandCounts[i] : 0;
            int newCount = _players[i].Hand.Count;
            if (!isDealPhase)
            {
                if (newCount > prevCount)
                {
                    // new tile drawn — mark it as last-drawn for UI (client-local)
                    _lastDrawnIndexByPlayer[i] = newCount - 1;
                    _lastDrawnTileByPlayer[i] = _players[i].Hand.Count > 0 ? _players[i].Hand[^1] : null;
                }
                else if (newCount < prevCount)
                {
                    _lastDrawnIndexByPlayer.Remove(i);
                    _lastDrawnTileByPlayer.Remove(i);
                }
                else if (!_lastDrawnIndexByPlayer.ContainsKey(i) && prevLastDrawnIndexByPlayer.TryGetValue(i, out var prevIdx))
                {
                    if (prevIdx >= 0 && prevIdx < newCount)
                    {
                        _lastDrawnIndexByPlayer[i] = prevIdx;
                        _lastDrawnTileByPlayer[i] = prevLastDrawnTileByPlayer.TryGetValue(i, out var prevTile) ? prevTile : null;
                    }
                }
            }

            // detect new melds and mark highlight locally
            int prevMeld = i < prevMeldCounts.Count ? prevMeldCounts[i] : 0;
            int newMeld = _players[i].Melds.Count;
            if (newMeld > prevMeld)
            {
                _meldHighlighted.Add(i);
                _globalPlayCounter++;
                _meldEventCounterByOwner[i] = _globalPlayCounter;
            }
        }

        if (localLastDrawnTile != null && _localPlayerIndex >= 0 && _localPlayerIndex < _players.Count)
        {
            int localIndex = _localPlayerIndex;
            int found = -1;
            var hand = _players[localIndex].Hand;
            for (int i = hand.Count - 1; i >= 0; i--)
            {
                if (hand[i] == localLastDrawnTile)
                {
                    found = i;
                    break;
                }
            }
            _lastDrawnIndexByPlayer[localIndex] = found;
        }

        if (_players.Count > 0 && _localPlayerIndex >= 0)
        {
            int localIndex = Math.Clamp(_localPlayerIndex, 0, _players.Count - 1);
            _onlineLocalHandCount = _players[localIndex].Hand.Count;
            if (prevHandCount.HasValue && prevHandCount.Value != _onlineLocalHandCount)
            {
                _onlineSelectedIndex = null;
            }
            if (!_currentTurnIndex.HasValue || _currentTurnIndex.Value != _localPlayerIndex)
            {
                _onlineSelectedIndex = null;
            }
            if (_onlineLocalHandCount == 0)
            {
                _onlineSelectedIndex = null;
            }

            bool localDrew = prevHandCount.HasValue && prevHandCount.Value < _onlineLocalHandCount;
            if (localDrew && _lastDrawnIndexByPlayer.TryGetValue(localIndex, out var lastIdx) && lastIdx >= 0)
            {
                _cursorByPlayer[localIndex] = Math.Clamp(lastIdx, 0, Math.Max(0, _onlineLocalHandCount - 1));
            }
            else if (localDrew && _onlineLocalHandCount > 0)
            {
                _cursorByPlayer[localIndex] = _onlineLocalHandCount - 1;
            }

            if (_currentTurnIndex == _localPlayerIndex && _onlineLocalHandCount > 0 && _onlineLocalHandCount % 3 == 2)
            {
                if (!_lastDrawnIndexByPlayer.ContainsKey(localIndex))
                {
                    _lastDrawnIndexByPlayer[localIndex] = _onlineLocalHandCount - 1;
                }
                _cursorByPlayer[localIndex] = Math.Clamp(_lastDrawnIndexByPlayer[localIndex], 0, _onlineLocalHandCount - 1);
            }
        }
    }

    private static (List<string> hand, List<bool> faceDown) ReconcileLocalHand(List<string> localHand, List<bool>? localFaceDown, List<string> serverHand)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var tile in serverHand)
        {
            counts[tile] = counts.TryGetValue(tile, out var c) ? c + 1 : 1;
        }

        localFaceDown ??= new List<bool>();
        var resultHand = new List<string>(serverHand.Count);
        var resultFaceDown = new List<bool>(serverHand.Count);

        for (int i = 0; i < localHand.Count; i++)
        {
            var tile = localHand[i];
            if (counts.TryGetValue(tile, out var c) && c > 0)
            {
                resultHand.Add(tile);
                resultFaceDown.Add(i < localFaceDown.Count && localFaceDown[i]);
                counts[tile] = c - 1;
            }
        }

        if (resultHand.Count < serverHand.Count)
        {
            foreach (var tile in serverHand)
            {
                if (counts.TryGetValue(tile, out var c) && c > 0)
                {
                    resultHand.Add(tile);
                    resultFaceDown.Add(false);
                    counts[tile] = c - 1;
                }
            }
        }

        return (resultHand, resultFaceDown);
    }

    private void SortHandWithFaceDown(Player player)
    {
        if (player.Hand.Count <= 1) return;

        var paired = player.Hand
            .Select((tile, index) => (Tile: tile, FaceDown: index < player.FaceDown.Count && player.FaceDown[index]))
            .ToList();
        paired.Sort((a, b) => CompareTiles(a.Tile, b.Tile));

        player.Hand.Clear();
        player.FaceDown.Clear();
        foreach (var (tile, faceDown) in paired)
        {
            player.Hand.Add(tile);
            player.FaceDown.Add(faceDown);
        }
    }

    private List<OnlineRoom> GetOnlineRoomList(out string? error)
    {
        error = null;
        var rooms = new List<OnlineRoom>();
        try
        {
            using var client = new TcpClient();
            client.Connect(IPAddress.Parse(OnlineServerIp), OnlineServerPort);
            using var reader = new StreamReader(client.GetStream(), Encoding.UTF8, leaveOpen: true);
            using var writer = new StreamWriter(client.GetStream(), Encoding.UTF8) { AutoFlush = true };
            writer.WriteLine("LIST");

            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                if (line.StartsWith("ERR|", StringComparison.Ordinal))
                {
                    error = line;
                    break;
                }
                if (line == "END") break;
                if (line.StartsWith("ROOMS|", StringComparison.Ordinal)) continue;
                if (!line.StartsWith("ROOM|", StringComparison.Ordinal)) continue;

                var parts = line.Split('|');
                if (parts.Length < 3) continue;
                var hostName = parts[2];
                rooms.Add(new OnlineRoom(parts[1], IPAddress.Loopback, LanPort, hostName));
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }
        return rooms;
    }

    private sealed record OnlineRoom(string Name, IPAddress HostAddress, int HostPort, string HostName);

    private void RunLanHost()
    {
        _lanHostMode = true;
        _localPlayerIndex = 3;
        _remoteClients.Clear();
        _onlineJoinedSeats.Clear();
        _offlinePlayers.Clear();
        _seatByAddress.Clear();
        _meldHighlighted.Clear();
        _playerNames.Clear();
        _playerNames[_localPlayerIndex] = _localPlayerName;
        _hosting = true;

        _hostListener = new TcpListener(IPAddress.Any, LanPort);
        _hostListener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _hostListener.Server.ExclusiveAddressUse = false;
        _hostListener.Start();

        _hostAcceptThread = new Thread(AcceptClients) { IsBackground = true };
        _hostAcceptThread.Start();

        _broadcastThread = new Thread(BroadcastHost) { IsBackground = true };
        _broadcastThread.Start();

        bool startGame = false;
        string? lastLobbyFrame = null;
        while (!startGame)
        {
            string frame = BuildLobbyFrame(_localPlayerIndex);
            if (!string.Equals(frame, lastLobbyFrame, StringComparison.Ordinal))
            {
                ResetFrame(clearConsole: true);
                SendClearToClients();
                WriteFrame(frame);
                BroadcastLobbyFrame();
                lastLobbyFrame = frame;
            }

            if (TryReadKeyNonBlocking(out var key))
            {
                if (key.Key == ConsoleKey.Escape)
                {
                    _hosting = false;
                    CloseHost();
                    _lanHostMode = false;
                    return;
                }
                if (key.Key == ConsoleKey.Spacebar)
                {
                    startGame = true;
                }
            }

            Thread.Sleep(200);
        }

        _hosting = false;
        try { _hostListener?.Stop(); } catch { }

        BroadcastLine("START");
        StartRound();

        BroadcastLine("MENU");
        CloseHost();
        _lanHostMode = false;
    }

    private string BuildLobbyFrame(int viewerIndex)
    {
        var sb = new StringBuilder();
        bool isHostView = viewerIndex == _localPlayerIndex;
        sb.AppendLine(isHostView ? "房主模式（端口 2014）" : "客户模式（端口 2014）");

        string hostLabel = isHostView ? "房主" : $"房主{FormatSeatLabel(viewerIndex, _localPlayerIndex)}";
        string hostName = _playerNames.TryGetValue(_localPlayerIndex, out var hostPlayerName)
            ? hostPlayerName
            : _localPlayerName;
        if (_onlineHostMode)
        {
            sb.AppendLine($"{hostLabel}：{hostName}");
        }
        else
        {
            sb.AppendLine($"{hostLabel}：{hostName} ({GetLocalIp()})");
        }
        sb.AppendLine();
        sb.AppendLine("已加入玩家：");
        sb.AppendLine();

        const int totalSeats = 4;
        if (isHostView)
        {
            for (int seat = 0; seat <= 2; seat++)
            {
                string label = FormatSeatLabel(viewerIndex, seat);
                bool joined = _remoteClients.ContainsKey(seat) || (_onlineHostMode && IsOnlineSeatJoined(seat));
                if (joined)
                {
                    string name = _playerNames.TryGetValue(seat, out var playerName) ? playerName : "玩家";
                    sb.AppendLine($"{label}：{name} 已加入");
                    sb.AppendLine();
                }
                else
                {
                    sb.AppendLine($"{label}：空");
                    sb.AppendLine();
                }
            }
        }
        else
        {
            var seats = new List<int>(3);
            int seat = viewerIndex;
            while (seats.Count < 3)
            {
                if (seat != _localPlayerIndex)
                {
                    seats.Add(seat);
                }
                seat = (seat + 1) % totalSeats;
            }

            foreach (var s in seats)
            {
                string label = FormatSeatLabel(viewerIndex, s);
                bool joined = s == viewerIndex || _remoteClients.ContainsKey(s) || (_onlineHostMode && IsOnlineSeatJoined(s));
                if (joined)
                {
                    string name = _playerNames.TryGetValue(s, out var playerName) ? playerName : "玩家";
                    sb.AppendLine($"{label}：{name} 已加入");
                    sb.AppendLine();
                }
                else
                {
                    sb.AppendLine($"{label}：空");
                    sb.AppendLine();
                }
            }
        }

        sb.AppendLine();
        sb.AppendLine(isHostView ? "空格开始，ESC 返回" : "按ESC 返回");
        return sb.ToString();
    }

    private static bool IsOnlineLobbyState(NetState state)
    {
        // If server explicitly reports lobby-like status, treat as lobby.
        if (!string.IsNullOrEmpty(state.Status) && (state.Status.Contains("等待房主开始", StringComparison.Ordinal) || state.Status.Contains("游戏准备中", StringComparison.Ordinal)))
        {
            return true;
        }
        if (state.Players == null || state.Players.Count != 4) return false;
        if (state.IsDealing || state.CurrentTurnIndex.HasValue) return false;
        if (state.LastDiscardPlayer != -1) return false;
        // If no player has any tiles/exposed melds/discards, this is a lobby state
        return state.Players.All(p => (p.HandCount == 0 || p.Hand == null || p.Hand.Count == 0) && (p.Discards == null || p.Discards.Count == 0) && (p.Melds == null || p.Melds.Count == 0));
    }

    private string BuildOnlineLobbyFrame(NetState state, string roomName)
    {
        int viewerIndex = Math.Clamp(_localPlayerIndex, 0, 3);
        bool isHostView = _localPlayerIndex == 3;
        var sb = new StringBuilder();
        sb.AppendLine($"联网房间：{roomName}");

        var hostName = state.Players.Count > 3 ? state.Players[3].Name : "房主";
        string hostLabel = isHostView ? "房主" : $"房主{GetSeatName(viewerIndex, 3)}";
        sb.AppendLine($"{hostLabel}：{hostName}");
        sb.AppendLine();
        sb.AppendLine("已加入玩家：");
        sb.AppendLine();

        const int totalSeats = 4;
        if (isHostView)
        {
            for (int seat = 0; seat <= 2; seat++)
            {
                var p = state.Players[seat];
                string label = GetSeatName(viewerIndex, seat);
                sb.AppendLine(p.IsHuman ? $"{label}：{p.Name} 已加入" : $"{label}：空");
                sb.AppendLine();
            }
        }
        else
        {
            var seats = new List<int>(3);
            int seat = viewerIndex;
            while (seats.Count < 3)
            {
                if (seat != 3)
                {
                    seats.Add(seat);
                }
                seat = (seat + 1) % totalSeats;
            }

            foreach (var s in seats)
            {
                var p = state.Players[s];
                string label = GetSeatName(viewerIndex, s);
                sb.AppendLine(p.IsHuman ? $"{label}：{p.Name} 已加入" : $"{label}：空");
                sb.AppendLine();
            }
        }

        sb.AppendLine();
        sb.AppendLine(isHostView ? "空格开始，ESC 返回" : "按ESC 返回");
        return sb.ToString();
    }

    private void BroadcastLobbyFrame()
    {
        foreach (var client in _remoteClients)
        {
            client.Value.SendFrameWithClear(BuildLobbyFrame(client.Key));
        }

        if (_onlineHostMode)
        {
            SendOnlineFrameToJoinedSeats(seat => BuildLobbyFrame(seat), clear: true);
        }
    }

    private bool TryReadKeyNonBlocking(out ConsoleKeyInfo key)
    {
        key = default;
        try
        {
            if (!Console.KeyAvailable) return false;
            key = Console.ReadKey(true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void SleepWithOverlay(int milliseconds)
    {
        int remaining = Math.Max(0, milliseconds);
        const int slice = 25;
        while (remaining > 0)
        {
            if (TryReadKeyNonBlocking(out var k) && k.Key == ConsoleKey.W)
            {
                ShowPrivacyOverlay();
            }

            int delay = Math.Min(slice, remaining);
            Thread.Sleep(delay);
            remaining -= delay;
        }
    }

    private static string GetLocalIp()
    {
        try
        {
            var host = Dns.GetHostEntry(Dns.GetHostName());
            var address = host.AddressList.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            return address?.ToString() ?? "未知";
        }
        catch
        {
            return "未知";
        }
    }

    // Format a tile for display according to current settings (text vs symbol mode)
    private string FormatTileForDisplay(string tile)
    {
        if (string.IsNullOrEmpty(tile)) return tile;
        if (!_useSymbolTiles) return tile;

        // numbered tiles like "五万" -> keep numeral but replace suit
        if (tile.Length >= 2 && Player.NumberMap.ContainsKey(tile[..1]))
        {
            var num = tile[..1];
            var suit = tile[^1].ToString();
            var mapped = suit switch
            {
                "万" => "万",
                // scheme 2: use solid circle for 饼 and vertical bar for 条 for clear, monospace-friendly symbols
                "条" => "丨",
                "饼" => "●",
                _ => suit
            };
            return num + mapped;
        }

        return tile;
    }

    private void RunLanClient()
    {
        Console.Clear();
        ResetFrame();
        WriteFrame("正在搜索局域网房间...\n");

        IPEndPoint? host = DiscoverHost();
        if (host == null)
        {
            WriteFrame("未找到房间，按任意键返回\n");
            TryReadKey(out _);
            return;
        }
        RunClientWithHost(host);
    }

    private void RunClientWithHost(IPEndPoint host)
    {
        using var client = new TcpClient();
        try
        {
            ResetFrame(clearConsole: true);
            WriteFrame("正在连接房主...\n");
            var connectTask = client.ConnectAsync(host.Address, host.Port);
            if (!connectTask.Wait(TimeSpan.FromSeconds(3)))
            {
                WriteFrame("连接超时，按任意键返回\n");
                TryReadKey(out _);
                return;
            }
        }
        catch
        {
            ResetFrame(clearConsole: true);
            WriteFrame("无法连接房主，按任意键返回\n");
            TryReadKey(out _);
            return;
        }
        var connection = new ClientConnection(client);

        // LAN 加入端默认依赖房主下发的 FRAME 渲染。
        // 清空本地残留状态，避免误用旧状态进入本地 BuildFrame 分支导致画面“卡住”。
        _players.Clear();
        _cursorByPlayer.Clear();
        _lastDrawnIndexByPlayer.Clear();
        _lastDrawnTileByPlayer.Clear();
        _onlineSelectedIndex = null;
        _lastServerStatus = null;

        connection.SendLine($"NAME|{_localPlayerName}");

        WriteFrame("已连接房主，等待开始...\n");

        int myIndex = -1;
        bool running = true;
        bool needClientClear = true; // ensure first inbound frame renders on a clean screen (Win10 residue fix)
        bool hostDisconnected = false;
        while (running)
        {
            if (TryReadKeyNonBlocking(out var hotkey) && hotkey.Key == ConsoleKey.W)
            {
                ShowPrivacyOverlay();
            }

            if (!connection.TryReadLineWithTimeout(30, out var line))
            {
                hostDisconnected = true;
                break;
            }
            if (line == null)
            {
                if (TryReadKeyNonBlocking(out var localKey) && localKey.Key == ConsoleKey.W)
                {
                    ShowPrivacyOverlay();
                }
                continue;
            }
            if (line.StartsWith("ROLE|", StringComparison.Ordinal))
            {
                int.TryParse(line.Split('|')[1], out myIndex);
                continue;
            }

            if (line == "START")
            {
                ResetFrame(clearConsole: true);
                needClientClear = true;
                continue;
            }

            if (line == "MENU")
            {
                running = false;
                break;
            }
            if (line == "CLEAR")
            {
                // immediate clear (used for lobby or other non-FRAME clears)
                ResetFrame(clearConsole: true);
                needClientClear = true;
                continue;
            }

            if (line.StartsWith("FRAME_CLEAR|", StringComparison.Ordinal))
            {
                var payload = line.Substring(12);
                var data = Convert.FromBase64String(payload);
                var frame = Encoding.UTF8.GetString(data);
                // atomic clear + frame from host
                ResetFrame(clearConsole: true);
                needClientClear = false;
                // Prefer rendering a local, seat-relative frame when we have reconciled state
                // so local cursor/selection/last-drawn highlighting are correct for this client.
                if (myIndex >= 0 && _players.Count > 0)
                {
                    int viewerIndex = Math.Clamp(myIndex, 0, _players.Count - 1);
                    int cursor = _cursorByPlayer.TryGetValue(viewerIndex, out var c) ? c : -1;
                    if (cursor < 0 && _players[viewerIndex].Hand.Count > 0) cursor = 0;
                    string? viewStatus = BuildOnlineStatus(viewerIndex, _lastServerStatus);
                    int? selected = viewerIndex == _localPlayerIndex ? _onlineSelectedIndex : null;
                    WriteFrame(BuildFrame(_players[viewerIndex], cursor, selected, viewStatus));
                }
                else
                {
                    WriteFrame(frame);
                }
                continue;
            }

            if (line.StartsWith("STATE|", StringComparison.Ordinal))
            {
                var payload = line.Substring(6);
                try
                {
                    var state = JsonSerializer.Deserialize<NetState>(payload, _onlineJsonOptions);
                    if (state != null)
                    {
                        _lastServerStatus = state.Status;
                        ApplyNetState(state);
                        // If lobby state, show lobby frame (room name unknown here) else show per-seat frame
                        if (IsOnlineLobbyState(state))
                        {
                            ResetFrame(clearConsole: true);
                            WriteFrame(BuildOnlineLobbyFrame(state, ""));
                            _onlineGameFrameInitialized = false;
                        }
                        else if (_players.Count == 0)
                        {
                            ResetFrame(clearConsole: true);
                            var wait = new StringBuilder();
                            wait.AppendLine("房间已创建，等待其他玩家加入...");
                            if (!string.IsNullOrEmpty(state.Status)) wait.AppendLine(state.Status);
                            WriteFrame(wait.ToString());
                        }
                        else
                        {
                            int viewerIndex = Math.Clamp(myIndex, 0, _players.Count - 1);
                            int cursor = _cursorByPlayer.TryGetValue(viewerIndex, out var c) ? c : -1;
                            if (cursor < 0 && _players[viewerIndex].Hand.Count > 0) cursor = 0;
                            string? viewStatus = BuildOnlineStatus(viewerIndex, state.Status);
                            if (needClientClear)
                            {
                                ResetFrame(clearConsole: true);
                                needClientClear = false;
                            }
                            int? selected = viewerIndex == _localPlayerIndex ? _onlineSelectedIndex : null;
                            WriteFrame(BuildFrame(_players[viewerIndex], cursor, selected, viewStatus));
                        }
                    }
                }
                catch (Exception ex)
                {
                    // Fallback: try JsonNode parse to avoid reflection issues
                    try
                    {
                        var node = JsonNode.Parse(payload) as JsonObject;
                        var fallback = new NetState();
                        if (node != null)
                        {
                            if (node.TryGetPropertyValue("Status", out var s)) fallback.Status = s?.GetValue<string>();
                            if (node.TryGetPropertyValue("IsDealing", out var d) && bool.TryParse(d?.ToString(), out var isDealing)) fallback.IsDealing = isDealing;
                            if (node.TryGetPropertyValue("CurrentTurnIndex", out var cti) && int.TryParse(cti?.ToString(), out var turnIdx)) fallback.CurrentTurnIndex = turnIdx;
                            if (node.TryGetPropertyValue("LastDiscardTile", out var ldt)) fallback.LastDiscardTile = ldt?.GetValue<string>();
                            if (node.TryGetPropertyValue("LastDiscardPlayer", out var ldp) && int.TryParse(ldp?.ToString(), out var ldpv)) fallback.LastDiscardPlayer = ldpv;
                            if (node.TryGetPropertyValue("PrevDiscardPlayer", out var pdp) && int.TryParse(pdp?.ToString(), out var pdpv)) fallback.PrevDiscardPlayer = pdpv;

                            if (node.TryGetPropertyValue("Players", out var playersNode) && playersNode is JsonArray parr)
                            {
                                foreach (var pnode in parr)
                                {
                                    if (pnode is not JsonObject pobj) continue;
                                    var np = new NetPlayer();
                                    if (pobj.TryGetPropertyValue("Name", out var n0)) np.Name = n0?.GetValue<string>() ?? string.Empty;
                                    if (pobj.TryGetPropertyValue("IsHuman", out var n1) && bool.TryParse(n1?.ToString(), out var ih)) np.IsHuman = ih;
                                    if (pobj.TryGetPropertyValue("Money", out var n2) && int.TryParse(n2?.ToString(), out var m)) np.Money = m;
                                    if (pobj.TryGetPropertyValue("HandCount", out var n7) && int.TryParse(n7?.ToString(), out var hc)) np.HandCount = hc;
                                    if (pobj.TryGetPropertyValue("Discards", out var n3) && n3 is JsonArray darr) np.Discards = darr.Select(x => x?.ToString() ?? string.Empty).ToList();
                                    if (pobj.TryGetPropertyValue("Melds", out var n4) && n4 is JsonArray marr) np.Melds = marr.Select(x => x?.ToString() ?? string.Empty).ToList();
                                    if (pobj.TryGetPropertyValue("Hand", out var n5) && n5 is JsonArray harr) np.Hand = harr.Select(x => x?.ToString() ?? string.Empty).ToList();
                                    if (pobj.TryGetPropertyValue("FaceDown", out var n6) && n6 is JsonArray farr) np.FaceDown = farr.Select(x => bool.TryParse(x?.ToString(), out var b) && b).ToList();
                                    fallback.Players.Add(np);
                                }
                            }
                        }

                        _lastServerStatus = fallback.Status;
                        ApplyNetState(fallback);
                        if (IsOnlineLobbyState(fallback))
                        {
                            ResetFrame(clearConsole: true);
                            WriteFrame(BuildOnlineLobbyFrame(fallback, ""));
                            _onlineGameFrameInitialized = false;
                        }
                        else if (_players.Count > 0)
                        {
                            int viewerIndex = Math.Clamp(myIndex, 0, _players.Count - 1);
                            int cursor = _cursorByPlayer.TryGetValue(viewerIndex, out var c) ? c : -1;
                            if (cursor < 0 && _players[viewerIndex].Hand.Count > 0) cursor = 0;
                            string? viewStatus = BuildOnlineStatus(viewerIndex, fallback.Status);
                            if (needClientClear) { ResetFrame(clearConsole: true); needClientClear = false; }
                            int? selected = viewerIndex == _localPlayerIndex ? _onlineSelectedIndex : null;
                            WriteFrame(BuildFrame(_players[viewerIndex], cursor, selected, viewStatus));
                        }
                    }
                    catch { }
                }
                continue;
            }

            if (line.StartsWith("FRAME|", StringComparison.Ordinal))
            {
                var payload = line.Substring(6);
                var data = Convert.FromBase64String(payload);
                var frame = Encoding.UTF8.GetString(data);
                if (needClientClear)
                {
                    ResetFrame(clearConsole: true);
                    needClientClear = false;
                }

                // Prefer rendering a local, seat-relative frame when we have reconciled state
                // so local cursor/selection/last-drawn highlighting are correct for this client.
                if (myIndex >= 0 && _players.Count > 0)
                {
                    int viewerIndex = Math.Clamp(myIndex, 0, _players.Count - 1);
                    int cursor = _cursorByPlayer.TryGetValue(viewerIndex, out var c) ? c : -1;
                    if (cursor < 0 && _players[viewerIndex].Hand.Count > 0) cursor = 0;
                    string? viewStatus = BuildOnlineStatus(viewerIndex, _lastServerStatus);
                    int? selected = viewerIndex == _localPlayerIndex ? _onlineSelectedIndex : null;
                    WriteFrame(BuildFrame(_players[viewerIndex], cursor, selected, viewStatus));
                }
                else
                {
                    WriteFrame(frame);
                }
                continue;
            }

            if (line.StartsWith("AI_DELAY|", StringComparison.Ordinal))
            {
                var s = line.Substring(9);
                try
                {
                    if (double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v))
                    {
                        _aiExtraDelaySeconds = Math.Max(0.0, v);
                    }
                }
                catch { }
                continue;
            }

            if (line == "INPUT")
            {
                // Avoid replaying buffered keys pressed while not awaiting input.
                ClearInputBuffer();
                if (!TryReadKey(out var key)) break;
                connection.SendLine($"KEY|{(int)key.Key}");
                continue;
            }
        }

        // If host disconnected unexpectedly, ask user whether to continue in single-player takeover
        if (hostDisconnected)
        {
            ResetFrame(clearConsole: true);
            WriteFrame("房主已断开连接，是否继续单机模式？ (Y/N)");
            while (true)
            {
                if (!TryReadKey(out var k))
                {
                    // on input error return to menu
                    break;
                }
                if (k.Key == ConsoleKey.Y)
                {
                    // continue as single-player: all AI take over
                    _forceAllAi = true;
                    _lanHostMode = false;
                    try { connection.Close(); } catch { }
                    StartRound();
                    _forceAllAi = false;
                    break;
                }
                if (k.Key == ConsoleKey.N || k.Key == ConsoleKey.Escape)
                {
                    try { connection.Close(); } catch { }
                    break;
                }
            }
        }
    }

    private void AcceptClients()
    {
        while (_hosting && _hostListener != null)
        {
            try
            {
                var client = _hostListener.AcceptTcpClient();
                var remoteAddress = (client.Client.RemoteEndPoint as IPEndPoint)?.Address;
                int index = GetNextRemoteIndex(remoteAddress);
                if (index < 0)
                {
                    client.Close();
                    continue;
                }

                var connection = new ClientConnection(client);
                string playerName = "玩家";
                if (connection.TryReadLine(out var nameLine) && nameLine != null && nameLine.StartsWith("NAME|", StringComparison.Ordinal))
                {
                    var parts = nameLine.Split('|', 2);
                    if (parts.Length > 1 && !string.IsNullOrWhiteSpace(parts[1]))
                    {
                        playerName = parts[1].Trim();
                    }
                }
                _remoteClients[index] = connection;
                if (remoteAddress != null) _seatByAddress[remoteAddress] = index;
                _offlinePlayers.Remove(index);
                _playerNames[index] = playerName;
                if (index >= 0 && index < _players.Count)
                {
                    _players[index].IsHuman = true;
                }
                connection.SendLine($"ROLE|{index}");
                // inform client of current host AI delay setting
                connection.SendLine($"AI_DELAY|{_aiExtraDelaySeconds.ToString(CultureInfo.InvariantCulture)}");
                string lobbyFrame = BuildLobbyFrame(index);
                connection.SendFrameWithClear(lobbyFrame);
                BroadcastLobbyFrame();
            }
            catch
            {
                break;
            }
        }
    }

    private int GetNextRemoteIndex(IPAddress? address = null)
    {
        if (address != null && _seatByAddress.TryGetValue(address, out var seat) && !_remoteClients.ContainsKey(seat))
        {
            return seat;
        }

        for (int i = 0; i <= 2; i++)
        {
            if (!_remoteClients.ContainsKey(i)) return i;
        }
        return -1;
    }

    private void BroadcastHost()
    {
        using var udp = new UdpClient();
        udp.EnableBroadcast = true;
        udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        udp.Client.Bind(new IPEndPoint(IPAddress.Any, LanPort));
        var announce = Encoding.UTF8.GetBytes("XHMJ_HOST");
        var response = Encoding.UTF8.GetBytes("XHMJ_HOST_ACK");
        var endpoint = new IPEndPoint(IPAddress.Broadcast, LanPort);
        while (_hosting)
        {
            try { udp.Send(announce, announce.Length, endpoint); }
            catch { }

            try
            {
                udp.Client.ReceiveTimeout = 200;
                var sender = new IPEndPoint(IPAddress.Any, 0);
                var data = udp.Receive(ref sender);
                var msg = Encoding.UTF8.GetString(data);
                if (msg.StartsWith("XHMJ_DISCOVER", StringComparison.Ordinal))
                {
                    udp.Send(response, response.Length, sender);
                }
            }
            catch (SocketException)
            {
            }

            Thread.Sleep(800);
        }
    }

    private IPEndPoint? DiscoverHost()
    {
        using var udp = new UdpClient();
        udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        udp.Client.Bind(new IPEndPoint(IPAddress.Any, LanPort));
        udp.Client.ReceiveTimeout = 1000;
        var discover = Encoding.UTF8.GetBytes("XHMJ_DISCOVER");
        var broadcast = new IPEndPoint(IPAddress.Broadcast, LanPort);
        var start = DateTime.UtcNow;
        while ((DateTime.UtcNow - start).TotalSeconds < 5)
        {
            try
            {
                try { udp.Send(discover, discover.Length, broadcast); }
                catch { }
                var endpoint = new IPEndPoint(IPAddress.Any, 0);
                var data = udp.Receive(ref endpoint);
                var msg = Encoding.UTF8.GetString(data);
                if (msg.StartsWith("XHMJ_HOST", StringComparison.Ordinal) || msg.StartsWith("XHMJ_HOST_ACK", StringComparison.Ordinal))
                {
                    return endpoint;
                }
            }
            catch (SocketException)
            {
            }
        }
        return null;
    }

    private void CloseHost()
    {
        _hosting = false;
        try { _hostListener?.Stop(); } catch { }
        _hostListener = null;
        foreach (var client in _remoteClients.Values)
        {
            client.Close();
        }
        _remoteClients.Clear();
        if (_onlineHostMode)
        {
            CloseOnlineServerConnection();
        }
    }

    private void ResetFrame(bool clearConsole = false)
    {
        if (clearConsole)
        {
            // Avoid Console.Clear() on clients/older Windows which causes visible flicker.
            // Prefer ANSI clear if enabled; otherwise overwrite previous lines with spaces.
            try
            {
                if (_ansiEnabled)
                {
                    // CSI 2 J = clear screen, CSI 3 J = clear scrollback, CSI H = home
                    Console.Write("\u001b[2J\u001b[3J\u001b[H");
                }
                else
                {
                    try
                    {
                        int width = Math.Max(1, Console.BufferWidth - 1);
                        int linesToClear = Math.Max(_lastFrameLines, Console.BufferHeight);
                        // move to top-left and overwrite last rendered lines
                            try { Console.SetCursorPosition(0, 0); } catch (ArgumentOutOfRangeException) { }
                        for (int i = 0; i < linesToClear; i++)
                        {
                            Console.Write(new string(' ', width));
                            Console.Write('\n');
                        }
                        try { Console.SetCursorPosition(0, 0); } catch (ArgumentOutOfRangeException) { }
                    }
                    catch
                    {
                        // Fallback to Console.Clear if direct buffer writes fail
                        Console.Clear();
                    }
                }
            }
            catch
            {
                try { Console.Clear(); } catch { }
            }
        }

        _lastFrameCache = string.Empty;
        _lastFrameLines = 0;
    }

    private static string StripAnsi(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\u001b' && i + 1 < text.Length && text[i + 1] == '[')
            {
                i += 2;
                while (i < text.Length && text[i] != 'm') i++;
                continue;
            }
            sb.Append(text[i]);
        }
        return sb.ToString();
    }

    private static bool TryEnableAnsi()
    {
        const int STD_OUTPUT_HANDLE = -11;
        const int ENABLE_VIRTUAL_TERMINAL_PROCESSING = 0x0004;

        try
        {
            var handle = GetStdHandle(STD_OUTPUT_HANDLE);
            if (handle == IntPtr.Zero || handle == new IntPtr(-1)) return false;
            if (!GetConsoleMode(handle, out int mode)) return false;
            if ((mode & ENABLE_VIRTUAL_TERMINAL_PROCESSING) != 0) return true;
            return SetConsoleMode(handle, mode | ENABLE_VIRTUAL_TERMINAL_PROCESSING);
        }
        catch
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int nStdHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetConsoleMode(IntPtr hConsoleHandle, out int lpMode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetConsoleMode(IntPtr hConsoleHandle, int dwMode);

    private static int GetVisibleLength(string text)
    {
        int length = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\u001b' && i + 1 < text.Length && text[i + 1] == '[')
            {
                i += 2;
                while (i < text.Length && text[i] != 'm') i++;
                continue;
            }
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                var rune = new Rune(text[i], text[i + 1]);
                length += GetRuneWidth(rune);
                i++;
                continue;
            }
            length += GetRuneWidth(new Rune(text[i]));
        }
        return length;
    }

    private static int GetRuneWidth(Rune rune)
    {
        int value = rune.Value;
        if ((value >= 0x1100 && value <= 0x115F) ||
            (value >= 0x2E80 && value <= 0xA4CF) ||
            (value >= 0xAC00 && value <= 0xD7A3) ||
            (value >= 0xF900 && value <= 0xFAFF) ||
            (value >= 0xFE10 && value <= 0xFE19) ||
            (value >= 0xFE30 && value <= 0xFE6F) ||
            (value >= 0xFF00 && value <= 0xFF60) ||
            (value >= 0xFFE0 && value <= 0xFFE6))
        {
            return 2;
        }
        return 1;
    }

    private static string TrimToVisibleWidth(string text, int width)
    {
        if (width <= 0) return string.Empty;
        var sb = new StringBuilder(text.Length);
        int visible = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\u001b' && i + 1 < text.Length && text[i + 1] == '[')
            {
                int start = i;
                i += 2;
                while (i < text.Length && text[i] != 'm') i++;
                if (i < text.Length)
                {
                    sb.Append(text, start, i - start + 1);
                }
                continue;
            }

            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                var rune = new Rune(text[i], text[i + 1]);
                int runeWidth = GetRuneWidth(rune);
                if (visible + runeWidth > width) break;
                sb.Append(text[i]);
                sb.Append(text[i + 1]);
                visible += runeWidth;
                i++;
                continue;
            }

            int widthValue = GetRuneWidth(new Rune(text[i]));
            if (visible + widthValue > width) break;
            sb.Append(text[i]);
            visible += widthValue;
        }
        return sb.ToString();
    }

    private static string PadRightVisible(string text, int width)
    {
        int visible = GetVisibleLength(text);
        if (visible >= width) return text;
        return text + new string(' ', width - visible);
    }

    private void TryMaximizeWindow()
    {
        try
        {
            int maxWidth = Console.LargestWindowWidth;
            int maxHeight = Console.LargestWindowHeight;
            if (maxWidth > 0 && maxHeight > 0)
            {
                int targetWidth = Math.Min(maxWidth, Console.WindowWidth);
                int desiredHeight = (int)Math.Ceiling(Console.WindowHeight * 4.0 / 3.0);
                int targetHeight = Math.Min(maxHeight, Math.Max(Console.WindowHeight, desiredHeight));
                if (Console.BufferWidth < targetWidth || Console.BufferHeight < targetHeight)
                {
                    try
                    {
                        Console.SetBufferSize(Math.Max(Console.BufferWidth, targetWidth), Math.Max(Console.BufferHeight, targetHeight));
                    }
                    catch (ArgumentOutOfRangeException)
                    {
                        // ignore invalid buffer size requests on some platforms
                    }
                    catch
                    {
                    }
                }
                try
                {
                    Console.SetWindowSize(targetWidth, targetHeight);
                }
                catch (ArgumentOutOfRangeException)
                {
                    // ignore
                }
                catch
                {
                }
                int left = Math.Max(0, (maxWidth - targetWidth) / 2);
                int top = Math.Max(0, (maxHeight - targetHeight) / 2);
                try
                {
                    Console.SetWindowPosition(left, top);
                }
                catch (ArgumentOutOfRangeException)
                {
                }
                catch
                {
                }
                ResetFrame();
            }
        }
        catch
        {
        }
    }

    private bool TryReadKey(out ConsoleKeyInfo key)
    {
        try
        {
            while (true)
            {
                if (_privacyOverlayEnabled)
                {
                    if (!TryReadKeyNonBlocking(out key))
                    {
                        Thread.Sleep(55);
                        continue;
                    }
                }
                else
                {
                    key = Console.ReadKey(true);
                }

                if (key.Key == ConsoleKey.W)
                {
                    if (CanUsePrivacyOverlay()) ShowPrivacyOverlay();
                    continue;
                }
                return true;
            }
        }
        catch (InvalidOperationException)
        {
            ShowStatus("当前环境不支持按键读取，已返回菜单。");
            _goMenuAfterRound = true;
            _exit = true;
            key = default;
            Thread.Sleep(800);
            return false;
        }
        catch (IOException)
        {
            ShowStatus("控制台不可用，已返回菜单。");
            _goMenuAfterRound = true;
            _exit = true;
            key = default;
            Thread.Sleep(800);
            return false;
        }
    }

    private bool CanUsePrivacyOverlay()
    {
        return true;
    }

    private void ShowPrivacyOverlay()
    {
        _privacyOverlayEnabled = !_privacyOverlayEnabled;
        if (_privacyOverlayEnabled)
        {
            _privacyOverlayLines.Clear();
            _privacyOverlayFrameInitialized = false;
            _privacyOverlayLastTick = 0;
        }
        else
        {
            _privacyOverlayFrameInitialized = false;
        }

        ResetFrame(clearConsole: true);
        if (!_privacyOverlayEnabled && !string.IsNullOrEmpty(_lastGameFrameCache))
        {
            WriteFrame(_lastGameFrameCache);
        }
    }

    private void StartPrivacyOverlayLoop()
    {
        if (_privacyOverlayThread != null) return;
        _privacyOverlayThreadRunning = true;
        _privacyOverlayThread = new Thread(() =>
        {
            while (_privacyOverlayThreadRunning)
            {
                if (_privacyOverlayEnabled)
                {
                    TryGetConsoleDimensions(out int w, out int h);
                    int width = Math.Max(40, w - 1);
                    int bodyLines = Math.Max(8, h);

                    if (_privacyOverlayWidth != width || _privacyOverlayHeight != bodyLines)
                    {
                        _privacyOverlayWidth = width;
                        _privacyOverlayHeight = bodyLines;
                        _privacyOverlayLines.Clear();
                        _privacyOverlayFrameInitialized = false;
                    }

                    while (_privacyOverlayLines.Count < bodyLines)
                    {
                        _privacyOverlayLines.Enqueue(BuildPrivacyCodeLine(width, _privacyRandom));
                    }

                    if (_ansiEnabled)
                    {
                        if (!_privacyOverlayFrameInitialized)
                        {
                            WriteFrame(BuildPrivacyOverlayFrame(w, h), forceOverlayRender: true);
                            _privacyOverlayFrameInitialized = true;
                        }
                        else
                        {
                            if (_privacyOverlayLines.Count >= bodyLines) _privacyOverlayLines.Dequeue();
                            var nextLine = BuildPrivacyCodeLine(width, _privacyRandom);
                            _privacyOverlayLines.Enqueue(nextLine);
                            var drawLine = PadRightVisible(TrimToVisibleWidth(nextLine, width), width);
                            lock (_renderSync)
                            {
                                Console.Write("\u001b[1S");
                                try { Console.SetCursorPosition(0, Math.Max(0, bodyLines - 1)); } catch { }
                                Console.Write(drawLine);
                            }
                        }
                        Thread.Sleep(45);
                    }
                    else
                    {
                        if (_privacyOverlayLines.Count >= bodyLines) _privacyOverlayLines.Dequeue();
                        _privacyOverlayLines.Enqueue(BuildPrivacyCodeLine(width, _privacyRandom));
                        WriteFrame(BuildPrivacyOverlayFrame(w, h), forceOverlayRender: true);
                        Thread.Sleep(70);
                    }
                }
                else
                {
                    Thread.Sleep(20);
                }
            }
        }) { IsBackground = true };
        _privacyOverlayThread.Start();
    }

    private void StopPrivacyOverlayLoop()
    {
        _privacyOverlayThreadRunning = false;
        if (_privacyOverlayThread != null)
        {
            try { _privacyOverlayThread.Join(200); } catch { }
            _privacyOverlayThread = null;
        }
    }

    private string BuildPrivacyOverlayFrame(int width, int height)
    {
        width = Math.Max(40, width - 1);
        int bodyLines = Math.Max(8, height);

        if (_privacyOverlayWidth != width || _privacyOverlayHeight != bodyLines)
        {
            _privacyOverlayWidth = width;
            _privacyOverlayHeight = bodyLines;
            _privacyOverlayLines.Clear();
        }

        while (_privacyOverlayLines.Count < bodyLines)
        {
            _privacyOverlayLines.Enqueue(BuildPrivacyCodeLine(width, _privacyRandom));
        }

        var sb = new StringBuilder();
        foreach (var line in _privacyOverlayLines)
        {
            sb.AppendLine(line);
        }

        return sb.ToString();
    }

    private static string BuildPrivacyCodeLine(int width, Random rng)
    {
        string[] colors = { "\u001b[32m", "\u001b[37m", "\u001b[94m" };
        var line = _privacyCodeLines[rng.Next(_privacyCodeLines.Length)];
        var color = colors[rng.Next(colors.Length)];
        return TrimToVisibleWidth(color + line + "\u001b[0m", width);
    }

    private void StartRound()
    {
        bool backToMenu = false;
        while (!backToMenu)
        {
            Console.Clear();
            _lastFrameLength = 0;
            _lastFrameLines = 0;
            _goMenuAfterRound = false;
            SendClearToClients(); // ensure remote consoles start from a clean screen
            _lastFrameLinesByClient.Clear(); // force next client frames to clear once at round start
            _lastDrawnTileByPlayer.Clear();
            _lastDrawnIndexByPlayer.Clear();
            _cursorByPlayer.Clear();
            _highlightClaimTiles = null;
            _claimSelectedIndices = null;
        _claimingPlayerIndex = null;
            _isMoveMode = false;
            _moveIndex = null;
            _movingPlayerIndex = null;
            _currentTurnIndex = null;
            _readyByPlayer.Clear();
            _gangClaimed = false;
            _lastClaimLabel = null;
            _lastSettlementLines = null;
            _playerBroke = false;
            InitPlayers(_players.Count > 0);

            // initialize per-viewer discard-highlight flags (each viewer controls their own)
            _showLastDiscardHighlightByViewer.Clear();
            for (int v = 0; v < _players.Count; v++) _showLastDiscardHighlightByViewer[v] = false;

            _dealerIndex = RollDiceForDealer();
            if (_goMenuAfterRound)
            {
                backToMenu = true;
                continue;
            }

            Console.Clear();
            _lastFrameCache = string.Empty;
            _lastFrameLines = 0;

            var deck = BuildDeck();
            Shuffle(deck);
            Deal(deck, _dealerIndex);
            _lastDiscardTile = null;
            _lastDiscardPlayer = -1;
            _prevDiscardPlayer = -1;

            int current = _dealerIndex;
            bool roundOver = false;
            while (!roundOver && deck.Count > 0 && !backToMenu)
            {
                roundOver = TakeTurn(current, deck, ref backToMenu, out var nextIndex);
                current = nextIndex;
            }

            if (_goMenuAfterRound) backToMenu = true;
        }
    }

    private bool TakeTurn(int current, List<string> deck, ref bool backToMenu, out int nextIndex)
    {
        _currentTurnIndex = current;
        nextIndex = (current + 1) % _players.Count;
        int actingIndex = current;
        var player = _players[current];
        var human = _players.Last();

        bool claimed = false;

        if (_lastDiscardTile != null)
        {
            if (ResolveDiscardClaims(current, deck, ref backToMenu, out actingIndex, out claimed))
            {
                nextIndex = (actingIndex + 1) % _players.Count;
                return true;
            }

            _currentTurnIndex = actingIndex;
            player = _players[actingIndex];
            if (claimed && _gangClaimed)
            {
                _gangClaimed = false;
                if (deck.Count > 0)
                {
                    if (player.IsHuman)
                    {
                        player.Draw(deck, appendAsNew: true);
                        _lastDrawnIndexByPlayer[actingIndex] = player.Hand.Count - 1;
                        _lastDrawnTileByPlayer[actingIndex] = player.Hand[^1];
                        _cursorByPlayer[actingIndex] = player.Hand.Count - 1;
                    }
                    else
                    {
                        player.Draw(deck);
                    }
                    UpdateReadyStatus(actingIndex);
                }
            }
        }

        if (claimed && !player.IsHuman)
        {
            // AI claimed (chi/peng/gang) and must discard immediately to avoid stalling.
            if (CanWin(player.Hand))
            {
                ShowAiWin(player, true);
                nextIndex = (actingIndex + 1) % _players.Count;
                return true;
            }

            RenderForPlayer(_localPlayerIndex, _players[_localPlayerIndex], -1, null, $"{player.Name} 思考中...", actingIndex);
            int aiMs = (int)Math.Round(1500 + (_aiExtraDelaySeconds * 1000));
            SleepWithOverlay(Math.Max(0, aiMs));
            var tile = player.DiscardForAi(_random);
            _lastDrawnTileByPlayer[actingIndex] = null;
            _lastDiscardTile = tile;
            _prevDiscardPlayer = _lastDiscardPlayer;
            _lastDiscardPlayer = actingIndex;
            for (int v = 0; v < _players.Count; v++) _showLastDiscardHighlightByViewer[v] = true;
            ResetFrameOnNewDiscardLine(player);
            UpdateReadyStatus(actingIndex);
            _globalPlayCounter++;
            _lastPlayCounterByViewer[actingIndex] = _globalPlayCounter;
            nextIndex = (actingIndex + 1) % _players.Count;
            return false;
        }

        if (!claimed)
        {
            // Only draw at turn start when player currently has 13 tiles (hand.Count % 3 == 1).
            // Dealer already has 14 after dealing and should not draw immediately.
            if (player.Hand.Count % 3 == 1 && deck.Count > 0)
            {
                if (player.IsHuman)
                {
                    // draw new tile and keep it at rightmost; move cursor to it
                    player.Draw(deck, appendAsNew: true);
                    _lastDrawnIndexByPlayer[actingIndex] = player.Hand.Count - 1;
                    _lastDrawnTileByPlayer[actingIndex] = player.Hand[^1];
                    _cursorByPlayer[actingIndex] = player.Hand.Count - 1;
                }
                else
                {
                    // AI: use existing behavior (may sort)
                    player.Draw(deck);
                }
            }
            UpdateReadyStatus(actingIndex);
        }

        bool canHu = CanWin(player.Hand);
        if (player.IsHuman)
        {
            ClearInputBuffer();
            int startCursor = 0;
            if (_lastDrawnIndexByPlayer.TryGetValue(actingIndex, out var lastIndex) && lastIndex >= 0 && lastIndex < player.Hand.Count)
            {
                startCursor = lastIndex;
            }
            var command = HumanTurn(player, actingIndex, deck, canHu, claimed, startCursor);
            if (command == HumanCommand.BackToMenu)
            {
                backToMenu = true;
                nextIndex = (actingIndex + 1) % _players.Count;
                return true;
            }
            if (command == HumanCommand.Hu)
            {
                HandleWin(player, true);
                nextIndex = (actingIndex + 1) % _players.Count;
                return true;
            }
        }
        else
        {
            if (canHu)
            {
                ShowAiWin(player, true);
                nextIndex = (actingIndex + 1) % _players.Count;
                return true;
            }
            
            RenderForPlayer(_localPlayerIndex, _players[_localPlayerIndex], -1, null, $"{player.Name} 思考中...", actingIndex);
            // Pause to make AI pacing feel natural: base 1.5s plus user-configurable extra delay
            int aiMs = (int)Math.Round(1500 + (_aiExtraDelaySeconds * 1000));
            SleepWithOverlay(Math.Max(0, aiMs));
            var tile = player.DiscardForAi(_random);
            _lastDrawnTileByPlayer[actingIndex] = null;
            _lastDiscardTile = tile;
            _prevDiscardPlayer = _lastDiscardPlayer;
            _lastDiscardPlayer = actingIndex;
            // when AI plays, all viewers should show the yellow last-discard highlight
            for (int v = 0; v < _players.Count; v++) _showLastDiscardHighlightByViewer[v] = true;
            ResetFrameOnNewDiscardLine(player);
            UpdateReadyStatus(actingIndex);
            // AI played -> increment global counter and record for that viewer index
            _globalPlayCounter++;
            _lastPlayCounterByViewer[actingIndex] = _globalPlayCounter;
            nextIndex = (actingIndex + 1) % _players.Count;
            return false;
        }
        
        nextIndex = (actingIndex + 1) % _players.Count;
        return false;
    }

    private bool TryAiClaim(Player player, int currentIndex, string tile)
    {
        // AI must not use flower tiles (wild) to claim others' discards.
        // Use the same exact-tile claim methods as human players.
        var options = BuildClaimOptions(player, currentIndex, tile);
        if (options.Count == 0) return false;

        if (options.Contains(ClaimType.Gang) && TryGang(player, tile))
        {
            _meldHighlighted.Add(currentIndex);
            return true;
        }
        if (options.Contains(ClaimType.Peng) && TryPeng(player, tile))
        {
            _meldHighlighted.Add(currentIndex);
            return true;
        }
        if (options.Contains(ClaimType.Chi) && TryChi(player, tile))
        {
            _meldHighlighted.Add(currentIndex);
            return true;
        }

        return false;
    }

    private static bool IsBetterClaim(ClaimType type, int needWild, ClaimType? best, int bestWild)
    {
        if (best == null) return true;
        if (needWild < bestWild) return true;
        if (needWild > bestWild) return false;
        return GetClaimPriority(type) > GetClaimPriority(best.Value);
    }

    private static int GetClaimPriority(ClaimType type)
    {
        return type switch
        {
            ClaimType.Gang => 3,
            ClaimType.Peng => 2,
            _ => 1
        };
    }

    private readonly struct ChiPlan
    {
        public ChiPlan(int off1, int off2, int wildNeeded)
        {
            Off1 = off1;
            Off2 = off2;
            WildNeeded = wildNeeded;
        }

        public int Off1 { get; }
        public int Off2 { get; }
        public int WildNeeded { get; }
    }

    private ChiPlan? GetBestChiPlan(Player player, string tile, int wildCount)
    {
        if (!ParseNumbered(tile, out var suit, out var num)) return null;

        var options = new (int off1, int off2)[] { (-2, -1), (-1, 1), (1, 2) };
        ChiPlan? best = null;
        foreach (var (off1, off2) in options)
        {
            var t1 = BuildNumberTile(suit, num + off1);
            var t2 = BuildNumberTile(suit, num + off2);
            if (t1 == null || t2 == null) continue;

            int missing = 0;
            if (!player.Hand.Contains(t1)) missing++;
            if (!player.Hand.Contains(t2)) missing++;

            if (missing > wildCount) continue;
            if (best == null || missing < best.Value.WildNeeded)
            {
                best = new ChiPlan(off1, off2, missing);
            }
        }

        return best;
    }

    private bool TryAiGang(Player player, string tile)
    {
        return TryGang(player, tile);
    }

    private bool TryAiPeng(Player player, string tile)
    {
        return TryPeng(player, tile);
    }

    private bool TryAiChi(Player player, string tile, ChiPlan plan)
    {
        // Ignore plan wild usage for AI; require exact tiles for chi.
        return TryChi(player, tile);
    }

    private bool TryClaimWithWild(Player player, IEnumerable<string> tilesFromHand, string label, string includeTile)
    {
        if (!HasTiles(player.Hand, tilesFromHand, allowWild: true)) return false;

        var used = new List<string>();
        foreach (var t in tilesFromHand)
        {
            if (RemoveExact(player, t))
            {
                used.Add(t);
                continue;
            }
            if (RemoveWild(player, out var wild))
            {
                used.Add(wild);
            }
        }

        used.Add(includeTile);
        player.Melds.Add(label + ": " + string.Join(" ", used));
        RemoveLastDiscardFromShooter();
        if (!player.IsHuman || !player.PreserveOrder)
        {
            player.SortHand();
        }
        return true;
    }

    private void InitPlayers(bool keepMoney = false)
    {
        Dictionary<string, int>? lastMoney = null;
        if (keepMoney && _players.Count == 4)
        {
            lastMoney = _players.ToDictionary(p => p.Name, p => p.Money);
        }

        _players.Clear();
        bool seat0Human = _lanHostMode && (_remoteClients.ContainsKey(0) || (_onlineHostMode && IsOnlineSeatJoined(0)));
        bool seat1Human = _lanHostMode && (_remoteClients.ContainsKey(1) || (_onlineHostMode && IsOnlineSeatJoined(1)));
        bool seat2Human = _lanHostMode && (_remoteClients.ContainsKey(2) || (_onlineHostMode && IsOnlineSeatJoined(2)));
        _players.Add(new Player("右家", seat0Human));
        _players.Add(new Player("对家", seat1Human));
        _players.Add(new Player("左家", seat2Human));
        // local player is human unless force-all-AI mode is active
        _players.Add(new Player("玩家", !_forceAllAi));

        if (lastMoney != null)
        {
            foreach (var p in _players)
            {
                if (lastMoney.TryGetValue(p.Name, out var money)) p.Money = money;
            }
        }
    }

    private List<string> BuildDeck()
    {
        var tiles = new List<string>();
        string[] numbers = { "一", "二", "三", "四", "五", "六", "七", "八", "九" };
        string[] suits = { "万", "条", "饼" };

        foreach (var n in numbers)
        {
            foreach (var s in suits)
            {
                for (int i = 0; i < 4; i++) tiles.Add(n + s);
            }
        }

        string[] winds = { "东", "南", "西", "北" };
        string[] dragons = { "中", "发", "白" };
        foreach (var w in winds) for (int i = 0; i < 4; i++) tiles.Add(w + "风");
        foreach (var d in dragons) for (int i = 0; i < 4; i++) tiles.Add(d);

        string[] flowers = { "梅", "兰", "竹", "菊", "春", "夏", "秋", "冬" };
        tiles.AddRange(flowers.Take(Math.Clamp(_flowerTileCount, 0, flowers.Length)));

        return tiles;
    }

    private int RollDiceForDealer()
    {
        bool autoRoll = false;
        while (true)
        {
            if (!autoRoll)
            {
                ResetFrame(clearConsole: true);
                SendClearToClients(); // show dice prompt on a clean screen for remotes
                var sb = new StringBuilder();
                sb.AppendLine("按空格摇色子，点数最高者为庄（如有并列需重摇）");
                sb.AppendLine("ESC 返回菜单");
                string frame = "按空格摇色子，点数最高者为庄（如有并列需重摇）\nESC 返回菜单";
                WriteFrame(frame);
                if (_lanHostMode)
                {
                    foreach (var client in _remoteClients.Values)
                    {
                        client.SendFrameWithClear("等待庄给出指令。\nESC 返回菜单");
                    }
                }
                if (_onlineHostMode)
                {
                    SendOnlineFrameToJoinedSeats(_ => "等待庄给出指令。\nESC 返回菜单", clear: true);
                }

                if (!TryReadKey(out var key)) { _goMenuAfterRound = true; return 0; }
                if (key.Key == ConsoleKey.Escape)
                {
                    _goMenuAfterRound = true;
                    return 0;
                }
                if (key.Key != ConsoleKey.Spacebar) continue;
            }

            autoRoll = false;

            var rolls = new int[_players.Count];
            for (int i = 0; i < _players.Count; i++) rolls[i] = _random.Next(1, 7);
            int max = rolls.Max();
            var winners = Enumerable.Range(0, _players.Count).Where(i => rolls[i] == max).ToList();

            var rsb = new StringBuilder();
            for (int i = 0; i < _players.Count; i++)
            {
                rsb.AppendLine($"{FormatSeatLabel(_localPlayerIndex, i)} 色子: {rolls[i]}");
                if (i < _players.Count - 1) rsb.AppendLine();
            }
            if (winners.Count == 1)
            {
                rsb.AppendLine();
                rsb.AppendLine($"庄家：\u001b[32m{FormatSeatLabel(_localPlayerIndex, winners[0])}\u001b[0m");
                rsb.AppendLine();
                rsb.AppendLine("按空格开始发牌，ESC 返回菜单");
                ResetFrame(clearConsole: true);
                SendClearToClients(); // clear before sending dice result frame
                string frame = rsb.ToString();
                WriteFrame(frame);
                if (_lanHostMode)
                {
                    foreach (var client in _remoteClients)
                    {
                        client.Value.SendFrameWithClear(BuildDiceResultFrame(client.Key, rolls, winners, isTie: false, isHostView: false));
                    }
                }
                if (_onlineHostMode)
                {
                    SendOnlineFrameToJoinedSeats(seat => BuildDiceResultFrame(seat, rolls, winners, isTie: false, isHostView: false), clear: true);
                }
                while (true)
                {
                    if (!TryReadKey(out var k2)) { _goMenuAfterRound = true; return 0; }
                    if (k2.Key == ConsoleKey.Escape) { _goMenuAfterRound = true; return 0; }
                    if (k2.Key == ConsoleKey.Spacebar)
                    {
                        SendClearToClients();
                        ResetFrame(clearConsole: true);
                        return winners[0];
                    }
                }
            }
            else
            {
                rsb.AppendLine();
                rsb.AppendLine("点数并列，空格重摇");
                rsb.AppendLine();
                rsb.AppendLine("ESC 返回菜单");
                ResetFrame(clearConsole: true);
                SendClearToClients(); // clear before sending tie frame
                string frame = rsb.ToString();
                WriteFrame(frame);
                if (_lanHostMode)
                {
                    foreach (var client in _remoteClients)
                    {
                        client.Value.SendFrameWithClear(BuildDiceResultFrame(client.Key, rolls, winners, isTie: true, isHostView: false));
                    }
                }
                if (_onlineHostMode)
                {
                    SendOnlineFrameToJoinedSeats(seat => BuildDiceResultFrame(seat, rolls, winners, isTie: true, isHostView: false), clear: true);
                }
                while (true)
                {
                    if (!TryReadKey(out var k2)) { _goMenuAfterRound = true; return 0; }
                    if (k2.Key == ConsoleKey.Escape) { _goMenuAfterRound = true; return 0; }
                    if (k2.Key == ConsoleKey.Spacebar)
                    {
                        autoRoll = true;
                        break;
                    }
                }
            }
        }
    }

    private void Shuffle(List<string> deck)
    {
        for (int i = deck.Count - 1; i > 0; i--)
        {
            int j = _random.Next(i + 1);
            (deck[i], deck[j]) = (deck[j], deck[i]);
        }
    }

    private string BuildDiceResultFrame(int viewerIndex, int[] rolls, List<int> winners, bool isTie, bool isHostView = true)
    {
        var sb = new StringBuilder();
        // Render seats in viewer-relative order: 玩家, 右家, 对家, 左家
        for (int off = 0; off < _players.Count; off++)
        {
            int i = (viewerIndex + off) % _players.Count;
            sb.AppendLine($"{FormatSeatLabel(viewerIndex, i)} 色子: {rolls[i]}");
            if (off < _players.Count - 1) sb.AppendLine();
        }

        if (!isTie && winners.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"庄家：\u001b[32m{FormatSeatLabel(viewerIndex, winners[0])}\u001b[0m");
            sb.AppendLine();
            sb.AppendLine(isHostView ? "按空格开始发牌，ESC 返回菜单" : "等待庄给出指令。\nESC 返回菜单");
        }
        else
        {
            sb.AppendLine();
            sb.AppendLine(isHostView ? "点数并列，空格重摇" : "点数并列，等待重摇指令。");
            sb.AppendLine();
            sb.AppendLine("ESC 返回菜单");
        }

        return sb.ToString();
    }

    private void Deal(List<string> deck, int startIndex)
    {
        _isDealing = true;
        // Deal in-game: 3 rounds each drawing 4 tiles per player, then each player draws 1,
        // and dealer draws an extra 1. Update UI after each player's draw so clients see progress.
        void DealAppend(Player p)
        {
            if (deck.Count == 0) return;
            var tile = deck[^1];
            deck.RemoveAt(deck.Count - 1);
            p.Hand.Add(tile);
            p.FaceDown.Add(false);
        }

        for (int round = 0; round < 3; round++)
        {
            for (int i = 0; i < _players.Count; i++)
            {
                int seat = (startIndex + i) % _players.Count;
                var p = _players[seat];
                // draw 4 tiles for this player in this round
                string? last = null;
                for (int k = 0; k < 4; k++)
                {
                    if (deck.Count == 0) break;
                    DealAppend(p);
                    last = p.Hand.Count > 0 ? p.Hand[^1] : null;
                }
                if (last != null) _lastDrawnTileByPlayer[seat] = last;
                // refresh UI so players see the newly drawn tiles
                RenderForPlayer(_localPlayerIndex, _players[_localPlayerIndex], -1, null, $"抓牌中... 第{round + 1}轮", startIndex);
                SleepWithOverlay(1000);
            }
        }

        // each player draws 1 more
        for (int i = 0; i < _players.Count; i++)
        {
            int seat = (startIndex + i) % _players.Count;
            var p = _players[seat];
            DealAppend(p);
            _lastDrawnTileByPlayer[seat] = p.Hand.Count > 0 ? p.Hand[^1] : null;
            RenderForPlayer(_localPlayerIndex, _players[_localPlayerIndex], -1, null, "开局准备", startIndex);
            SleepWithOverlay(1000);
        }

        // dealer draws one extra (so dealer has 14)
        var dealer = _players[startIndex];
        DealAppend(dealer);
        _lastDrawnTileByPlayer[startIndex] = dealer.Hand.Count > 0 ? dealer.Hand[^1] : null;
        RenderForPlayer(_localPlayerIndex, _players[_localPlayerIndex], -1, null, "开局准备", startIndex);
        SleepWithOverlay(1000);
        _readyByPlayer.Clear();
        for (int i = 0; i < _players.Count; i++)
        {
            _readyByPlayer[i] = IsReadyHand(_players[i].Hand);
        }
        _isDealing = false;
        // After initial deal, auto-arrange hands for players who haven't manually reordered
        for (int i = 0; i < _players.Count; i++)
        {
            if (!_players[i].PreserveOrder)
            {
                _players[i].SortHand();
            }
            // move cursor to first tile by default
            if (_players[i].Hand.Count > 0) _cursorByPlayer[i] = 0;
            // keep local player's last drawn marker so the last dealt tile is red
            if (i == _localPlayerIndex && _players[i].Hand.Count > 0)
            {
                _lastDrawnIndexByPlayer[i] = _players[i].Hand.Count - 1;
                _lastDrawnTileByPlayer[i] = _players[i].Hand[^1];
                _cursorByPlayer[i] = _players[i].Hand.Count - 1;
            }
            else
            {
                _lastDrawnTileByPlayer.Remove(i);
                _lastDrawnIndexByPlayer.Remove(i);
            }
        }
    }

    private void ShowStatusForViewers(Func<int, string> messageBuilder)
    {
        string localFrame = messageBuilder(_localPlayerIndex) + "\n";
        WriteFrame(localFrame);
        if (_lanHostMode)
        {
            foreach (var client in _remoteClients)
            {
                client.Value.SendFrame(messageBuilder(client.Key) + "\n");
            }
        }
    }

    private HumanCommand HumanTurn(Player player, int playerIndex, List<string> deck, bool canHu, bool claimed, int startCursor)
    {
        int cursor = Math.Clamp(startCursor, 0, Math.Max(0, player.Hand.Count - 1));
        int? selected = null;
        EnsureFaceDownSize(player);

        while (true)
        {
            // Online-host remote human explicit commands (e.g., DISCARD/GANG) come from relay queue.
            if (!IsLocalPlayerIndex(playerIndex) && _onlineHostMode)
            {
                if (TryPeekOnlineInput(playerIndex, out var queued) && !string.IsNullOrEmpty(queued))
                {
                    if (queued.StartsWith("MOVE|", StringComparison.Ordinal))
                    {
                        _ = TryDequeueOnlineInput(playerIndex, out queued);
                        var parts = queued!.Split('|');
                        if (parts.Length >= 3 && int.TryParse(parts[1], out var fromIndex) && int.TryParse(parts[2], out var toIndex))
                        {
                            if (fromIndex >= 0 && fromIndex < player.Hand.Count)
                            {
                                toIndex = Math.Clamp(toIndex, 0, player.Hand.Count);
                                var tile = player.Hand[fromIndex];
                                var faceDown = (fromIndex >= 0 && fromIndex < player.FaceDown.Count) ? player.FaceDown[fromIndex] : false;
                                player.Hand.RemoveAt(fromIndex);
                                if (fromIndex >= 0 && fromIndex < player.FaceDown.Count) player.FaceDown.RemoveAt(fromIndex);
                                if (toIndex > fromIndex) toIndex--;
                                toIndex = Math.Clamp(toIndex, 0, player.Hand.Count);
                                player.Hand.Insert(toIndex, tile);
                                player.FaceDown.Insert(toIndex, faceDown);
                            }
                        }
                        continue;
                    }
                    if (queued.StartsWith("FACEDOWN|", StringComparison.Ordinal))
                    {
                        _ = TryDequeueOnlineInput(playerIndex, out queued);
                        var parts = queued!.Split('|');
                        if (parts.Length >= 3 && int.TryParse(parts[1], out var faceIndex) && int.TryParse(parts[2], out var downInt))
                        {
                            bool isDown = downInt != 0;
                            if (faceIndex >= 0 && faceIndex < player.FaceDown.Count)
                            {
                                player.FaceDown[faceIndex] = isDown;
                            }
                        }
                        continue;
                    }
                    if (queued.StartsWith("DISCARD|", StringComparison.Ordinal))
                    {
                        _ = TryDequeueOnlineInput(playerIndex, out queued);
                        var token = queued!.Split('|', 2).ElementAtOrDefault(1) ?? string.Empty;
                        int discardIndex = -1;
                        if (int.TryParse(token, out var idx))
                        {
                            discardIndex = idx;
                        }
                        else if (!string.IsNullOrEmpty(token))
                        {
                            discardIndex = player.Hand.IndexOf(token);
                        }

                        if (discardIndex >= 0 && discardIndex < player.Hand.Count)
                        {
                            int wasLastIndex = player.Hand.Count - 1;
                            bool discardedOld = discardIndex != wasLastIndex;
                            var tile = player.DiscardAt(discardIndex);
                            _lastDiscardTile = tile;
                            _prevDiscardPlayer = _lastDiscardPlayer;
                            _lastDiscardPlayer = _players.IndexOf(player);
                            _lastDrawnTileByPlayer[playerIndex] = null;
                            _highlightClaimTiles = null;
                            _isMoveMode = false;
                            _moveIndex = null;
                            _movingPlayerIndex = null;
                            ResetFrameOnNewDiscardLine(player);
                            UpdateReadyStatus(playerIndex);
                            _globalPlayCounter++;
                            _lastPlayCounterByViewer[playerIndex] = _globalPlayCounter;
                            for (int v = 0; v < _players.Count; v++) _showLastDiscardHighlightByViewer[v] = true;
                            if (playerIndex >= 0 && playerIndex < _players.Count) _showLastDiscardHighlightByViewer[playerIndex] = false;
                            _currentTurnIndex = null;
                            RenderForPlayer(playerIndex, player, -1, null, null, playerIndex);
                            if (discardedOld && _lastDrawnIndexByPlayer.TryGetValue(playerIndex, out var lastIdx) && lastIdx == wasLastIndex)
                            {
                                _lastDrawnIndexByPlayer[playerIndex] = player.Hand.Count - 1;
                                PlaceNewTileInOrder(player, playerIndex);
                            }
                            return HumanCommand.Played;
                        }
                    }
                    else if (queued.StartsWith("GANG|", StringComparison.Ordinal) && !_isMoveMode)
                    {
                        _ = TryDequeueOnlineInput(playerIndex, out queued);
                        var gangTileCmd = queued!.Split('|', 2).ElementAtOrDefault(1) ?? string.Empty;
                        if (!string.IsNullOrEmpty(gangTileCmd) && TrySelfGang(player, gangTileCmd))
                        {
                            _lastDrawnTileByPlayer[playerIndex] = null;
                            if (deck.Count > 0)
                            {
                                player.Draw(deck, appendAsNew: true);
                                _lastDrawnIndexByPlayer[playerIndex] = player.Hand.Count - 1;
                                _lastDrawnTileByPlayer[playerIndex] = player.Hand[^1];
                                _cursorByPlayer[playerIndex] = player.Hand.Count - 1;
                            }
                            UpdateReadyStatus(playerIndex);
                            _isMoveMode = false;
                            _moveIndex = null;
                            _movingPlayerIndex = null;
                            continue;
                        }
                    }
                }
            }

            // recompute canHu each loop in case hand changed (e.g., after draw / 杠补张)
            bool canHuLocal = CanWin(player.Hand);

            string? status = "轮到你出牌";
            if (canHuLocal) status = "可以胡牌，按 H 胡牌";
            else if (claimed)
            {
                status = _lastClaimLabel ?? "已吃/碰/杠，选择出一张牌";
            }
            bool canSelfGang = false;
            string? gangTile = null;
            if (cursor >= 0 && cursor < player.Hand.Count)
            {
                gangTile = player.Hand[cursor];
                canSelfGang = CanSelfGang(player, gangTile);
            }
            if (canSelfGang)
            {
                status = status == "轮到你出牌" ? "可以杠，按 G 杠" : $"{status}，按 G 杠";
            }
            if (_isMoveMode) status = "移动模式：左右移动，按下键放下";
            RenderForPlayer(playerIndex, player, cursor, selected, status, playerIndex);
            if (!TryReadKeyForPlayer(playerIndex, out var key))
            {
                if (!player.IsHuman)
                {
                    if (canHu) return HumanCommand.Hu;
                    var tile = player.DiscardForAi(_random);
                    _lastDiscardTile = tile;
                    _prevDiscardPlayer = _lastDiscardPlayer;
                    _lastDiscardPlayer = _players.IndexOf(player);
                    _lastDrawnTileByPlayer[playerIndex] = null;
                    _meldHighlighted.Remove(playerIndex);
                    _highlightClaimTiles = null;
                    _isMoveMode = false;
                    _moveIndex = null;
                    ResetFrameOnNewDiscardLine(player);
                    return HumanCommand.Played;
                }
                return HumanCommand.BackToMenu;
            }
            if (key.Key == ConsoleKey.Escape)
            {
                return HumanCommand.BackToMenu;
            }
            if (key.Key == ConsoleKey.H && canHuLocal)
            {
                return HumanCommand.Hu;
            }
            if (key.Key == ConsoleKey.G && canSelfGang && gangTile != null && !_isMoveMode)
            {
                TrySelfGang(player, gangTile);
                _lastDrawnTileByPlayer[playerIndex] = null;
                if (deck.Count > 0)
                {
                    // draw new tile and keep at rightmost for human player
                    player.Draw(deck, appendAsNew: true);
                    _lastDrawnIndexByPlayer[playerIndex] = player.Hand.Count - 1;
                    _lastDrawnTileByPlayer[playerIndex] = player.Hand[^1];
                    _cursorByPlayer[playerIndex] = player.Hand.Count - 1;
                }
                UpdateReadyStatus(playerIndex);
                _isMoveMode = false;
                _moveIndex = null;
                _movingPlayerIndex = null;
                cursor = Math.Clamp(cursor, 0, Math.Max(0, player.Hand.Count - 1));
                continue;
            }
            if (key.Key == ConsoleKey.UpArrow)
            {
                if (cursor >= 0 && cursor < player.FaceDown.Count && player.FaceDown[cursor])
                {
                    player.FaceDown[cursor] = false;
                    continue;
                }
                if (!_isMoveMode)
                {
                    _isMoveMode = true;
                    _moveIndex = cursor;
                    _movingPlayerIndex = playerIndex;
                    selected = null;
                }
                continue;
            }
            if (key.Key == ConsoleKey.LeftArrow)
            {
                cursor = (cursor - 1 + player.Hand.Count) % player.Hand.Count;
            }
            else if (key.Key == ConsoleKey.RightArrow)
            {
                cursor = (cursor + 1) % player.Hand.Count;
            }
            else if (key.Key == ConsoleKey.DownArrow)
            {
                if (_isMoveMode)
                {
                    if (_moveIndex.HasValue && _moveIndex.Value >= 0 && _moveIndex.Value < player.Hand.Count)
                    {
                        int from = _moveIndex.Value;
                        int to = cursor;
                        var tile = player.Hand[from];
                        bool faceDown = player.FaceDown[from];
                        player.Hand.RemoveAt(from);
                        player.FaceDown.RemoveAt(from);
                        if (to > from) to--;
                        to = Math.Clamp(to, 0, player.Hand.Count);
                        player.Hand.Insert(to, tile);
                        player.FaceDown.Insert(to, faceDown);
                        cursor = to;
                        player.PreserveOrder = true;
                    }
                    _isMoveMode = false;
                    _moveIndex = null;
                    _movingPlayerIndex = null;
                }
                else if (selected.HasValue)
                {
                    selected = null;
                }
                else if (cursor >= 0 && cursor < player.FaceDown.Count)
                {
                    player.FaceDown[cursor] = true;
                }
                else
                {
                    selected = null;
                }
            }
            else if (key.Key == ConsoleKey.Spacebar)
            {
                if (_isMoveMode) continue;
                if (cursor >= 0 && cursor < player.FaceDown.Count && player.FaceDown[cursor])
                {
                    player.FaceDown[cursor] = false;
                    continue;
                }
                if (selected == cursor)
                {
                    int wasLastIndex = player.Hand.Count - 1;
                    bool discardedOld = cursor != wasLastIndex;
                    var tile = player.DiscardAt(cursor);
                    _lastDiscardTile = tile;
                    _prevDiscardPlayer = _lastDiscardPlayer;
                    _lastDiscardPlayer = _players.IndexOf(player);
                    _lastDrawnTileByPlayer[playerIndex] = null;
                    _highlightClaimTiles = null;
                    _isMoveMode = false;
                    _moveIndex = null;
                    _movingPlayerIndex = null;
                    ResetFrameOnNewDiscardLine(player);
                    UpdateReadyStatus(playerIndex);
                    // mark that this viewer has played -> clear their pending meld highlights
                    _globalPlayCounter++;
                    _lastPlayCounterByViewer[playerIndex] = _globalPlayCounter;
                    // After the local player finishes a discard, each viewer controls their own highlight:
                    // mark all viewers to show highlights, then clear the highlight for the acting viewer only
                    for (int v = 0; v < _players.Count; v++) _showLastDiscardHighlightByViewer[v] = true;
                    if (playerIndex >= 0 && playerIndex < _players.Count) _showLastDiscardHighlightByViewer[playerIndex] = false;
                    _currentTurnIndex = null;
                    RenderForPlayer(playerIndex, player, -1, null, null, playerIndex);
                    if (discardedOld && _lastDrawnIndexByPlayer.TryGetValue(playerIndex, out var lastIdx) && lastIdx == wasLastIndex)
                    {
                        _lastDrawnIndexByPlayer[playerIndex] = player.Hand.Count - 1;
                        PlaceNewTileInOrder(player, playerIndex);
                    }
                    return HumanCommand.Played;
                }
                selected = cursor;
            }
        }
    }

    private void RenderBoard(Player human, int cursor = -1, int? selected = null, string? status = null)
    {
        WriteFrame(BuildFrame(human, cursor, selected, status));
    }

    private void WriteFrame(string frame, bool forceOverlayRender = false)
    {
        if (!forceOverlayRender) _lastGameFrameCache = frame;
        if (_privacyOverlayEnabled && !forceOverlayRender) return;

        lock (_renderSync)
        {

            if (!_ansiEnabled)
            {
                frame = StripAnsi(frame);
            }
            TryGetConsoleDimensions(out int windowWidth, out int windowHeight);
        // compute lines early so we can detect changes in frame height and
        // force a full clear to avoid visual residue when the layout wraps
        // (e.g. 出牌区域换行导致的残影).
        var newLines = frame.Replace("\r", string.Empty).Split('\n');
        if (windowWidth != _lastWindowWidth || windowHeight != _lastWindowHeight)
        {
            // When the console window is resized (maximize on Win11), perform a full reset
            // using ResetFrame(clearConsole: true) which prefers ANSI clear + scrollback clear
            // when available. This prevents visual residue in the scrollback/backbuffer.
            _lastWindowWidth = windowWidth;
            _lastWindowHeight = windowHeight;
            try
            {
                ResetFrame(clearConsole: true);
            }
            catch
            {
                try { Console.Clear(); } catch { }
            }

            // Try to match the buffer to the window to avoid large scrollback area that
            // can make old content visible after resize. Ignore failures (platform limits).
            try
            {
                Console.SetBufferSize(Math.Max(1, windowWidth), Math.Max(1, windowHeight));
            }
            catch (ArgumentOutOfRangeException)
            {
                // Ignore invalid buffer size requests coming from some platforms
            }
            catch
            {
            }
        }

        // Do not force a full clear on every frame-height change here.
        // Discard-row wrapping is handled at the moment of discard via
        // ResetFrameOnNewDiscardLine(player) which calls ResetFrame(clearConsole: true)
        // only when a player's discard list actually wraps to a new line.
        // Keep the fast-path skip when frame unchanged.
        if (frame == _lastFrameCache) return;

        if (Console.BufferWidth < windowWidth || Console.BufferHeight < windowHeight)
        {
            try { Console.SetBufferSize(Math.Max(Console.BufferWidth, windowWidth), Math.Max(Console.BufferHeight, windowHeight)); }
            catch { }
        }

        int width = Math.Max(1, windowWidth - 1); // 避免写满后自动换行


        var lines = newLines;

        try { Console.SetCursorPosition(0, 0); } catch (ArgumentOutOfRangeException) { } catch { }
        for (int i = 0; i < lines.Length; i++)
        {
            var line = TrimToVisibleWidth(lines[i], width);
            Console.Write(PadRightVisible(line, width));
            Console.Write('\n');
        }

        // clear remaining lines from previous frame
        for (int i = lines.Length; i < _lastFrameLines; i++)
        {
            Console.Write(new string(' ', width));
            Console.Write('\n');
        }

            _lastFrameLines = lines.Length;
            _lastFrameCache = frame;
        }
    }

    private void ShowStatus(string message)
    {
        string frame = message + "\n";
        WriteFrame(frame);
        if (_lanHostMode)
        {
            foreach (var client in _remoteClients.Values)
            {
                client.SendFrame(frame);
            }
        }
    }

    private void DrawHiddenRow(StringBuilder sb, string name, int count, bool highlight = false)
    {
        if (highlight) sb.Append("\u001b[35m");
        // legacy: this prints a named hidden row (used rarely); keep behavior but without extra header
        sb.AppendLine(name);
        sb.AppendLine();
        for (int i = 0; i < count; i++) sb.Append("[##] ");
        if (highlight) sb.Append("\u001b[0m");
        sb.AppendLine();
    }

    private void DrawOtherSeatBlock(StringBuilder sb, string labelWithName, int playerIndex, int handCount, List<string> discards, List<string> melds, bool highlight, string? discardHighlight)
    {
        // highlight header when this player is the current actor
        if (_currentTurnIndex.HasValue && _currentTurnIndex.Value == playerIndex)
        {
            sb.AppendLine($"\u001b[33m==================  {labelWithName} 区域  ===================\u001b[0m");
        }
        else
        {
            sb.AppendLine($"==================  {labelWithName} 区域  ===================");
        }
        sb.AppendLine();
        // face-down / hidden tiles
        if (highlight) sb.Append("\u001b[35m");
        for (int i = 0; i < handCount; i++) sb.Append("[##] ");
        if (highlight) sb.Append("\u001b[0m");
        sb.AppendLine();
        sb.AppendLine();
        // exposed rows
        // use DrawExposedRow but labels expect no trailing colon (DrawExposedRow will add ":")
        DrawExposedRow(sb, "出牌区", discards, discardHighlight);
        sb.AppendLine();
        DrawExposedRow(sb, "吃碰杠", melds);
    }

    private void DrawPlayerBlock(StringBuilder sb, string labelWithName, Player human, int humanIndex, int cursor, int? selected, string? discardHighlight)
    {
        bool humanReady = !_isDealing && _readyByPlayer.TryGetValue(humanIndex, out var readyValue) && readyValue;
        if (humanReady)
        {
            sb.AppendLine($"\u001b[35m================== {labelWithName} 区域  ===================\u001b[0m");
        }
        else if (_currentTurnIndex.HasValue && _currentTurnIndex.Value == humanIndex)
        {
            sb.AppendLine($"\u001b[33m================== {labelWithName} 区域  ===================\u001b[0m");
        }
        else
        {
            sb.AppendLine($"================== {labelWithName} 区域  ===================");
        }
        sb.AppendLine();
        // player's exposed rows:出牌 then 吃碰杠
        DrawExposedRow(sb, "出牌", human.Discards, discardHighlight);
        sb.AppendLine();
        DrawExposedRow(sb, "吃碰杠", human.Melds);
        sb.AppendLine();
        sb.AppendLine("手牌:");
        sb.AppendLine();
        // now render hand inline as before
        EnsureFaceDownSize(human);
        _lastDrawnTileByPlayer.TryGetValue(humanIndex, out var lastDrawn);
        bool hasLastDrawnIndex = _lastDrawnIndexByPlayer.TryGetValue(humanIndex, out var lastDrawnIndex);
        var claimSelected = humanIndex == _claimingPlayerIndex ? _claimSelectedIndices : null;
        for (int i = 0; i < human.Hand.Count; i++)
        {
            // render a small gap before a freshly-drawn tile that sits at the rightmost
            if (hasLastDrawnIndex && lastDrawnIndex == human.Hand.Count - 1 && i == lastDrawnIndex && i > 0)
            {
                sb.Append("  ");
            }
            var tile = human.Hand[i];
            bool isCursor = i == cursor;
            bool isSelected = selected == i;
            bool isClaimSelected = claimSelected?.Contains(i) == true;
            bool isNewDraw = hasLastDrawnIndex && lastDrawnIndex == i;
            bool isClaimHighlight = false;
            if (_pendingClaimTilesByPlayer.TryGetValue(humanIndex, out var pending) && pending != null && pending.Contains(tile)) isClaimHighlight = true;
            else if (humanIndex == _claimingPlayerIndex && _highlightClaimTiles?.Contains(tile) == true) isClaimHighlight = true;
            bool isMoveHighlight = _isMoveMode && _movingPlayerIndex == humanIndex && _currentTurnIndex == humanIndex && _moveIndex == i;
            bool isFaceDown = i < human.FaceDown.Count && human.FaceDown[i];
            string? color = null;
            if (!isFaceDown)
            {
                if (isMoveHighlight) color = "\u001b[32m";
                else if (isClaimSelected) color = "\u001b[33m";
                else if (isSelected) color = "\u001b[36m";
                else if (isNewDraw) color = "\u001b[31m";
                else if (isClaimHighlight) color = "\u001b[96m";
            }
            if (color != null) sb.Append(color);
            if (isCursor) sb.Append('>'); else sb.Append(' ');
            sb.Append('[').Append(isFaceDown ? "##" : FormatTileForDisplay(tile)).Append(']').Append(' ');
            if (color != null) sb.Append("\u001b[0m");
        }
        sb.AppendLine();
    }

    private void DrawExposedRow(StringBuilder sb, string label, List<string> tiles, string? highlightColor = null, int? maxLines = null)
    {
        const int perLine = 12;
        int lines = Math.Max(1, (tiles.Count + perLine - 1) / perLine);
        if (maxLines.HasValue) lines = Math.Min(lines, Math.Max(1, maxLines.Value));
        for (int l = 0; l < lines; l++)
        {
            if (l == 0) sb.Append((label + ":").PadRight(6)); else sb.Append("      ");
            if (tiles.Count == 0 && l == 0)
            {
                sb.Append("(无)");
            }
            else
            {
                var slice = tiles.Skip(l * perLine).Take(perLine).ToList();
                for (int i = 0; i < slice.Count; i++)
                {
                    var tile = slice[i];
                    bool hl = highlightColor != null && (l * perLine + i == tiles.Count - 1);
                    if (hl) sb.Append(highlightColor);
                    sb.Append('[').Append(FormatTileForDisplay(tile)).Append(']');
                    if (hl) sb.Append("\u001b[0m");
                    sb.Append(' ');
                }
            }
            sb.AppendLine();
        }
    }

    private void DrawHumanRows(StringBuilder sb, Player human, int humanIndex, int cursor, int? selected)
    {
        bool humanReady = !_isDealing && _readyByPlayer.TryGetValue(humanIndex, out var humanReadyValue) && humanReadyValue;
        if (humanReady) sb.Append("\u001b[35m");
        sb.AppendLine("----------------- 玩家区域 ------------------------------------------------");
        if (humanReady) sb.Append("\u001b[0m");
        DrawExposedRow(sb, "出牌", human.Discards, GetDiscardHighlightColor(humanIndex, humanIndex));
        sb.AppendLine();
        DrawExposedRow(sb, "吃碰杠", human.Melds);
        sb.AppendLine();
        sb.AppendLine("手牌:");
        sb.AppendLine();
        EnsureFaceDownSize(human);
        _lastDrawnTileByPlayer.TryGetValue(humanIndex, out var lastDrawn);
        bool hasLastDrawnIndex = _lastDrawnIndexByPlayer.TryGetValue(humanIndex, out var lastDrawnIndex);
        var claimSelected = humanIndex == _claimingPlayerIndex ? _claimSelectedIndices : null;
        for (int i = 0; i < human.Hand.Count; i++)
        {
            // render a small gap before a freshly-drawn tile that sits at the rightmost
            if (hasLastDrawnIndex && lastDrawnIndex == human.Hand.Count - 1 && i == lastDrawnIndex && i > 0)
            {
                sb.Append("  ");
            }
            var tile = human.Hand[i];
            bool isCursor = i == cursor;
            bool isSelected = selected == i;
            bool isClaimSelected = claimSelected?.Contains(i) == true;
            bool isNewDraw = hasLastDrawnIndex && lastDrawnIndex == i;
            bool isClaimHighlight = false;
            // show pending claim highlights (sky-blue) if set for this player
            if (_pendingClaimTilesByPlayer.TryGetValue(humanIndex, out var pending) && pending != null && pending.Contains(tile))
            {
                isClaimHighlight = true;
            }
            else if (humanIndex == _claimingPlayerIndex && _highlightClaimTiles?.Contains(tile) == true)
            {
                isClaimHighlight = true;
            }
            bool isMoveHighlight = _isMoveMode && _movingPlayerIndex == humanIndex && _currentTurnIndex == humanIndex && _moveIndex == i;
            bool isFaceDown = i < human.FaceDown.Count && human.FaceDown[i];
            string? color = null;
            if (!isFaceDown)
            {
                if (isMoveHighlight) color = "\u001b[32m";
                else if (isClaimSelected) color = "\u001b[33m";
                else if (isSelected) color = "\u001b[36m";
                else if (isNewDraw) color = "\u001b[31m";
                else if (isClaimHighlight) color = "\u001b[96m";
            }
            if (color != null) sb.Append(color);
            if (isCursor) sb.Append('>');
            else sb.Append(' ');
            sb.Append('[').Append(isFaceDown ? "##" : FormatTileForDisplay(tile)).Append(']').Append(' ');
            if (color != null) sb.Append("\u001b[0m");
        }
        sb.AppendLine();
        // bottom separator rendered by BuildFrame
    }

    private string? GetDiscardHighlightColor(int viewerIndex, int playerIndex)
    {
        // If there's no recorded last discarder, nothing to highlight
        if (_lastDiscardPlayer < 0) return null;

        // Only the player who performed the last discard should be considered for yellow highlight
        if (playerIndex != _lastDiscardPlayer) return null;

        // Do not highlight the viewer's own discard (viewer shouldn't see their own last discard highlighted)
        if (viewerIndex == playerIndex) return null;

        // If this viewer currently has a pending claim for the last discard, show it in sky-blue
        if (_pendingClaimTilesByPlayer.TryGetValue(viewerIndex, out var pending) && pending != null)
        {
            return "\u001b[96m";
        }

        // Otherwise highlight the last discard of this player in yellow
        return "\u001b[33m";
    }

    private ClaimResult HandleClaim(Player player, int currentIndex, bool canRon)
    {
        if (_lastDiscardTile == null) return ClaimResult.Pass;

        var options = BuildClaimOptions(player, currentIndex, _lastDiscardTile);
        if (options.Count == 0 && !canRon) return ClaimResult.Pass;

        _highlightClaimTiles = BuildClaimHighlightTiles(player, _lastDiscardTile, options);
        _claimSelectedIndices = options.Contains(ClaimType.Chi) ? new HashSet<int>() : null;
        _claimingPlayerIndex = currentIndex;
        int cursor = 0;
        while (true)
        {
            var msg = new StringBuilder();
            if (canRon) msg.Append("可胡(H) ");
            if (options.Contains(ClaimType.Chi)) msg.Append("吃(C) ");
            if (options.Contains(ClaimType.Peng)) msg.Append("碰(P) ");
            if (options.Contains(ClaimType.Gang)) msg.Append("杠(G) ");
            msg.Append("空格过，ESC 返回菜单");
            RenderForPlayer(currentIndex, player, cursor, null, msg.ToString(), currentIndex);

            if (!TryReadKeyForPlayer(currentIndex, out var key))
            {
                _highlightClaimTiles = null;
                _claimSelectedIndices = null;
                _claimingPlayerIndex = null;
                return player.IsHuman ? ClaimResult.BackToMenu : ClaimResult.Pass;
            }
            if (key.Key == ConsoleKey.Escape) { _highlightClaimTiles = null; _claimSelectedIndices = null; _claimingPlayerIndex = null; return ClaimResult.BackToMenu; }
            if (canRon && key.Key == ConsoleKey.H) return ClaimResult.Hu;
            if (key.Key == ConsoleKey.LeftArrow)
            {
                if (player.Hand.Count > 0)
                {
                    cursor = (cursor - 1 + player.Hand.Count) % player.Hand.Count;
                }
                continue;
            }
            if (key.Key == ConsoleKey.RightArrow)
            {
                if (player.Hand.Count > 0)
                {
                    cursor = (cursor + 1) % player.Hand.Count;
                }
                continue;
            }
            if (key.Key == ConsoleKey.UpArrow)
            {
                if (options.Contains(ClaimType.Chi) && _highlightClaimTiles != null && cursor >= 0 && cursor < player.Hand.Count)
                {
                    var tile = player.Hand[cursor];
                    if (_highlightClaimTiles.Contains(tile) && _claimSelectedIndices != null)
                    {
                        if (_claimSelectedIndices.Contains(cursor)) _claimSelectedIndices.Remove(cursor);
                        else if (_claimSelectedIndices.Count < 2) _claimSelectedIndices.Add(cursor);
                    }
                }
                continue;
            }
            if (key.Key == ConsoleKey.C && options.Contains(ClaimType.Chi))
            {
                if (_claimSelectedIndices != null && _claimSelectedIndices.Count == 2)
                {
                    var selected = _claimSelectedIndices.Select(i => player.Hand[i]).ToList();
                    if (TryChiSelected(player, _lastDiscardTile, selected[0], selected[1]))
                    {
                        _lastClaimLabel = "已吃牌，请选择出一张牌";
                        _lastDiscardTile = null; _lastDiscardPlayer = -1; _highlightClaimTiles = null;
                        ClearLastDrawnMarker(currentIndex);
                        _meldHighlighted.Add(currentIndex);
                        _claimSelectedIndices = null;
                        _claimingPlayerIndex = null;
                        UpdateReadyStatus(currentIndex);
                        return ClaimResult.Claimed;
                    }
                }
                if (TryChi(player, _lastDiscardTile))
                {
                    _lastClaimLabel = "已吃牌，请选择出一张牌";
                    _lastDiscardTile = null; _lastDiscardPlayer = -1; _highlightClaimTiles = null;
                    ClearLastDrawnMarker(currentIndex);
                    _meldHighlighted.Add(currentIndex);
                    _claimSelectedIndices = null;
                    _claimingPlayerIndex = null;
                    UpdateReadyStatus(currentIndex);
                    return ClaimResult.Claimed;
                }
            }
            if (key.Key == ConsoleKey.P && options.Contains(ClaimType.Peng))
            {
                if (TryPeng(player, _lastDiscardTile))
                {
                    _lastClaimLabel = "已碰，请出一张牌";
                    _lastDiscardTile = null; _lastDiscardPlayer = -1; _highlightClaimTiles = null;
                    ClearLastDrawnMarker(currentIndex);
                    _meldHighlighted.Add(currentIndex);
                    _claimSelectedIndices = null;
                    _claimingPlayerIndex = null;
                    UpdateReadyStatus(currentIndex);
                    return ClaimResult.Claimed;
                }
            }
            if (key.Key == ConsoleKey.G && options.Contains(ClaimType.Gang))
            {
                if (TryGang(player, _lastDiscardTile))
                {
                    _lastClaimLabel = "明杠，请出牌";
                    _lastDiscardTile = null; _lastDiscardPlayer = -1; _highlightClaimTiles = null;
                    ClearLastDrawnMarker(currentIndex);
                    _meldHighlighted.Add(currentIndex);
                    _claimSelectedIndices = null;
                    _claimingPlayerIndex = null;
                    UpdateReadyStatus(currentIndex);
                    return ClaimResult.Claimed;
                }
            }
            if (key.Key == ConsoleKey.Spacebar) { _highlightClaimTiles = null; _claimSelectedIndices = null; _claimingPlayerIndex = null; return ClaimResult.Pass; }
        }
    }

    private HashSet<string> BuildClaimHighlightTiles(Player player, string tile, List<ClaimType> options)
    {
        var highlights = new HashSet<string>();
        if (options.Contains(ClaimType.Peng) || options.Contains(ClaimType.Gang))
        {
            if (player.Hand.Contains(tile)) highlights.Add(tile);
        }

        if (options.Contains(ClaimType.Chi) && ParseNumbered(tile, out var suit, out var num))
        {
            var sequences = new (int off1, int off2)[] { (-2, -1), (-1, 1), (1, 2) };
            foreach (var (off1, off2) in sequences)
            {
                var t1 = BuildNumberTile(suit, num + off1);
                var t2 = BuildNumberTile(suit, num + off2);
                if (t1 == null || t2 == null) continue;
                if (player.Hand.Contains(t1) && player.Hand.Contains(t2))
                {
                    highlights.Add(t1);
                    highlights.Add(t2);
                }
            }
        }

        return highlights;
    }

    private List<ClaimType> BuildClaimOptions(Player player, int currentIndex, string tile)
    {
        var list = new List<ClaimType>();
        bool isNext = (_lastDiscardPlayer + 1) % _players.Count == currentIndex;
        if (isNext && CanChi(player.Hand, tile)) list.Add(ClaimType.Chi);
        if (CanPeng(player.Hand, tile)) list.Add(ClaimType.Peng);
        if (CanGang(player.Hand, tile)) list.Add(ClaimType.Gang);
        return list;
    }

    private bool TryChi(Player player, string tile)
    {
        if (!CanChi(player.Hand, tile)) return false;
        if (!TryBuildSequence(player, tile, -2, -1))
            if (!TryBuildSequence(player, tile, -1, 1))
                if (!TryBuildSequence(player, tile, 1, 2)) return false;
        RemoveLastDiscardFromShooter();
        return true;
    }

    private bool TryChiSelected(Player player, string tile, string t1, string t2)
    {
        if (!ParseNumbered(tile, out var suit, out var num)) return false;
        if (!ParseNumbered(t1, out var suit1, out var num1)) return false;
        if (!ParseNumbered(t2, out var suit2, out var num2)) return false;
        if (suit1 != suit || suit2 != suit) return false;

        var nums = new[] { num, num1, num2 };
        Array.Sort(nums);
        if (!(nums[0] + 1 == nums[1] && nums[1] + 1 == nums[2])) return false;
        if (!HasTiles(player.Hand, new[] { t1, t2 }, allowWild: false)) return false;

        ConsumeTiles(player, new[] { t1, t2 }, "吃", tile);
        RemoveLastDiscardFromShooter();
        return true;
    }

    private bool TryBuildSequence(Player player, string tile, int off1, int off2)
    {
        if (!ParseNumbered(tile, out var suit, out var num)) return false;
        var need1 = BuildNumberTile(suit, num + off1);
        var need2 = BuildNumberTile(suit, num + off2);
        if (need1 == null || need2 == null) return false;

        if (!HasTiles(player.Hand, new[] { need1, need2 }, allowWild: false)) return false;
        ConsumeTiles(player, new[] { need1, need2 }, "吃", tile);
        return true;
    }

    private bool TryPeng(Player player, string tile)
    {
        if (!CanPeng(player.Hand, tile)) return false;
        ConsumeTiles(player, Enumerable.Repeat(tile, 2), "碰", tile);
        RemoveLastDiscardFromShooter();
        return true;
    }

    private bool TryGang(Player player, string tile)
    {
        if (!CanGang(player.Hand, tile)) return false;
        ConsumeTiles(player, Enumerable.Repeat(tile, 3), "明杠", tile);
        RemoveLastDiscardFromShooter();
        return true;
    }

    private void ConsumeTiles(Player player, IEnumerable<string> tilesFromHand, string label, string? includeTile = null)
    {
        var used = new List<string>();
        foreach (var t in tilesFromHand)
        {
            if (RemoveExact(player, t)) used.Add(t);
        }
        if (includeTile != null) used.Add(includeTile);
        player.Melds.Add(label + ": " + string.Join(" ", used));
        if (!player.IsHuman || !player.PreserveOrder)
        {
            player.SortHand();
        }
        // mark meld highlight event for viewers: highlight until each viewer has played once after this event
        int owner = _players.IndexOf(player);
        if (owner >= 0)
        {
            _meldHighlighted.Add(owner);
            _meldEventCounterByOwner[owner] = _globalPlayCounter;
        }
    }

    private static bool RemoveExact(Player player, string tile)
    {
        int idx = player.Hand.IndexOf(tile);
        if (idx >= 0)
        {
            player.Hand.RemoveAt(idx);
            if (idx < player.FaceDown.Count) player.FaceDown.RemoveAt(idx);
            return true;
        }
        return false;
    }

    private static bool RemoveWild(Player player, out string tile)
    {
        int idx = player.Hand.FindIndex(IsWild);
        if (idx >= 0)
        {
            tile = player.Hand[idx];
            player.Hand.RemoveAt(idx);
            if (idx < player.FaceDown.Count) player.FaceDown.RemoveAt(idx);
            return true;
        }
        tile = string.Empty;
        return false;
    }

    private static bool RemoveExact(List<string> hand, string tile)
    {
        int idx = hand.IndexOf(tile);
        if (idx >= 0)
        {
            hand.RemoveAt(idx);
            return true;
        }
        return false;
    }

    private static bool RemoveWild(List<string> hand, out string tile)
    {
        int idx = hand.FindIndex(IsWild);
        if (idx >= 0)
        {
            tile = hand[idx];
            hand.RemoveAt(idx);
            return true;
        }
        tile = string.Empty;
        return false;
    }

    private int CompareTiles(string a, string b)
    {
        var ka = GetTileSortKey(a);
        var kb = GetTileSortKey(b);
        if (ka.category != kb.category) return ka.category.CompareTo(kb.category);
        if (ka.subOrder != kb.subOrder) return ka.subOrder.CompareTo(kb.subOrder);
        return ka.number.CompareTo(kb.number);
    }

    private void PlaceNewTileInOrder(Player player, int playerIndex)
    {
        if (!_lastDrawnIndexByPlayer.TryGetValue(playerIndex, out var idx)) return;
        if (idx < 0 || idx >= player.Hand.Count)
        {
            _lastDrawnIndexByPlayer.Remove(playerIndex);
            _lastDrawnTileByPlayer.Remove(playerIndex);
            return;
        }

        var tile = player.Hand[idx];
        // remove the new tile from the rightmost spot
        player.Hand.RemoveAt(idx);
        if (idx < player.FaceDown.Count) player.FaceDown.RemoveAt(idx);

        if (!player.PreserveOrder)
        {
            // full sort is acceptable when player hasn't manually reordered
            player.Hand.Add(tile);
            player.SortHand();
            int newIdx = player.Hand.IndexOf(tile);
            _lastDrawnIndexByPlayer[playerIndex] = newIdx >= 0 ? newIdx : 0;
            _lastDrawnTileByPlayer[playerIndex] = tile;
            _cursorByPlayer[playerIndex] = _lastDrawnIndexByPlayer[playerIndex];
            return;
        }

        // Preserve relative order but try to place the new tile into the appropriate suit/category block
        int insert = player.Hand.Count;
        var key = GetTileSortKey(tile);

        // First try to find same category + subOrder group (e.g., same suit) and insert in numeric order
        for (int i = 0; i < player.Hand.Count; i++)
        {
            var k = GetTileSortKey(player.Hand[i]);
            if (k.category == key.category && k.subOrder == key.subOrder)
            {
                // within the group, place before first tile larger than new tile
                if (CompareTiles(tile, player.Hand[i]) < 0)
                {
                    insert = i;
                    break;
                }
                // otherwise continue to append to end of this group
                // find end of group
                int j = i + 1;
                while (j < player.Hand.Count)
                {
                    var kj = GetTileSortKey(player.Hand[j]);
                    if (kj.category != key.category || kj.subOrder != key.subOrder) break;
                    if (CompareTiles(tile, player.Hand[j]) < 0)
                    {
                        insert = j;
                        break;
                    }
                    j++;
                }
                if (insert != player.Hand.Count) break;
                insert = j;
                break;
            }
        }

        // If no same-group found, insert before first tile that should come after the new tile
        if (insert == player.Hand.Count)
        {
            for (int i = 0; i < player.Hand.Count; i++)
            {
                var k = GetTileSortKey(player.Hand[i]);
                // if current tile's sort key is greater than new tile's key, insert before it
                if (k.category > key.category || (k.category == key.category && k.subOrder > key.subOrder))
                {
                    insert = i;
                    break;
                }
            }
        }

        if (insert < 0) insert = 0;
        if (insert > player.Hand.Count) insert = player.Hand.Count;
        player.Hand.Insert(insert, tile);
        player.FaceDown.Insert(insert, false);
        _lastDrawnIndexByPlayer[playerIndex] = insert;
        _lastDrawnTileByPlayer[playerIndex] = tile;
        _cursorByPlayer[playerIndex] = insert;
    }

    private bool HasTiles(List<string> hand, IEnumerable<string> needed, bool allowWild = true)
    {
        var temp = new List<string>(hand);
        foreach (var n in needed)
        {
            if (RemoveExact(temp, n)) continue;
            if (allowWild)
            {
                if (!RemoveWild(temp, out _)) return false;
            }
            else return false;
        }
        return true;
    }

    private bool CanChi(List<string> hand, string tile)
    {
        if (!ParseNumbered(tile, out var suit, out var num)) return false;
        return CheckSeq(hand, suit, num - 2, num - 1) || CheckSeq(hand, suit, num - 1, num + 1) || CheckSeq(hand, suit, num + 1, num + 2);
    }

    private bool CheckSeq(List<string> hand, string suit, int n1, int n2)
    {
        var t1 = BuildNumberTile(suit, n1);
        var t2 = BuildNumberTile(suit, n2);
        if (t1 == null || t2 == null) return false;
        return HasTiles(hand, new[] { t1, t2 }, allowWild: false);
    }

    private bool CanPeng(List<string> hand, string tile)
    {
        int count = hand.Count(t => t == tile);
        return count >= 2;
    }

    private bool CanGang(List<string> hand, string tile)
    {
        int count = hand.Count(t => t == tile);
        return count >= 3;
    }

    private bool CanSelfGang(Player player, string tile)
    {
        if (IsWild(tile)) return false;
        if (player.Hand.Count(t => t == tile) >= 4) return true;
        return player.Hand.Contains(tile) && player.Melds.Any(m => IsPengMeldOfTile(m, tile));
    }

    private bool TrySelfGang(Player player, string tile)
    {
        if (IsWild(tile)) return false;

        if (player.Hand.Count(t => t == tile) >= 4)
        {
            ConsumeTiles(player, Enumerable.Repeat(tile, 4), "暗杠");
            return true;
        }

        if (!player.Hand.Contains(tile)) return false;

        int pengIndex = player.Melds.FindIndex(m => IsPengMeldOfTile(m, tile));
        if (pengIndex < 0) return false;

        if (!RemoveExact(player, tile)) return false;
        player.Melds[pengIndex] = $"明杠: {tile} {tile} {tile} {tile}";

        int owner = _players.IndexOf(player);
        if (owner >= 0)
        {
            _meldHighlighted.Add(owner);
            _meldEventCounterByOwner[owner] = _globalPlayCounter;
        }

        return true;
    }

    private static bool IsPengMeldOfTile(string meld, string tile)
    {
        if (!meld.StartsWith("碰", StringComparison.Ordinal)) return false;
        var parts = meld.Split(':', 2);
        if (parts.Length < 2) return false;
        var tokens = parts[1]
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim())
            .Where(t => t.Length > 0)
            .ToList();
        return tokens.Count == 3 && tokens.All(t => t == tile);
    }

    private static bool IsWild(string tile) => Player.Flowers.Contains(tile);

    private bool ParseNumbered(string tile, out string suit, out int number)
    {
        suit = string.Empty;
        number = 0;
        if (tile.Length < 2) return false;
        if (!Player.NumberMap.TryGetValue(tile[..1], out number)) return false;
        suit = tile[^1].ToString();
        return Array.IndexOf(Player.SuitOrder, suit) >= 0;
    }

    private string? BuildNumberTile(string suit, int number)
    {
        if (number < 1 || number > 9) return null;
        var kv = Player.NumberMap.FirstOrDefault(k => k.Value == number);
        if (string.IsNullOrEmpty(kv.Key)) return null;
        return kv.Key + suit;
    }

    private bool CanWinWithAddedTile(List<string> hand, string tile)
    {
        var copy = new List<string>(hand) { tile };
        return CanWin(copy);
    }

    private bool CanWin(List<string> hand)
    {
        if (hand.Count % 3 != 2) return false;
        var tiles = new Dictionary<string, int>();
        int wild = 0;
        foreach (var t in hand)
        {
            if (IsWild(t)) { wild++; continue; }
            tiles[t] = tiles.TryGetValue(t, out var c) ? c + 1 : 1;
        }

        var keys = tiles.Keys.ToList();
        foreach (var k in keys)
        {
            int take = Math.Min(2, tiles[k]);
            int needWild = 2 - take;
            if (needWild > wild) continue;

            tiles[k] -= take;
            if (tiles[k] == 0) tiles.Remove(k);
            if (TryMelds(new Dictionary<string, int>(tiles), wild - needWild)) return true;
            tiles[k] = tiles.TryGetValue(k, out var v) ? v + take : take; // restore
        }

        if (wild >= 2)
        {
            if (TryMelds(new Dictionary<string, int>(tiles), wild - 2)) return true;
        }
        return false;
    }

    private bool TryMelds(Dictionary<string, int> tiles, int wild)
    {
        string? first = tiles.FirstOrDefault(kv => kv.Value > 0).Key;
        if (first == null) return true;

        // Try pong
        int count = tiles[first];
        int needWild = 3 - count;
        if (needWild <= wild)
        {
            if (count >= 3) tiles[first] = count - 3; else tiles.Remove(first);
            if (TryMelds(new Dictionary<string, int>(tiles), wild - needWild)) return true;
            tiles[first] = count;
        }

        // Try chow if numbered
        if (ParseNumbered(first, out var suit, out var num))
        {
            var seqOffsets = new[]
            {
                new[] { -2, -1, 0 },
                new[] { -1, 0, 1 },
                new[] { 0, 1, 2 }
            };
            foreach (var offsets in seqOffsets)
            {
                var seq = offsets.Select(offset => BuildNumberTile(suit, num + offset)).ToArray();
                if (seq.Any(t => t == null)) continue;

                int need = 0;
                var temp = new Dictionary<string, int>(tiles);
                foreach (var t in seq)
                {
                    if (t == null) continue;
                    if (temp.TryGetValue(t, out var c) && c > 0)
                    {
                        if (c == 1) temp.Remove(t); else temp[t] = c - 1;
                    }
                    else
                    {
                        need++;
                    }
                }

                if (need <= wild && TryMelds(temp, wild - need))
                {
                    return true;
                }
            }
        }

        // Try dragon sequence 中发白
        if (DragonSeq(first, out var dIndex))
        {
            var seq = new[] { "中", "发", "白" };
            int need = 0;
            var removed = new List<(string, int)>();
            for (int i = 0; i < 3; i++)
            {
                var t = seq[i];
                if (tiles.TryGetValue(t, out var c) && c > 0)
                {
                    tiles[t] = c - 1;
                    removed.Add((t, c));
                }
                else need++;
            }
            if (need <= wild)
            {
                if (TryMelds(new Dictionary<string, int>(tiles), wild - need)) return true;
            }
            foreach (var (t, c) in removed) tiles[t] = c;
        }
        return false;
    }

    private bool DragonSeq(string tile, out int idx)
    {
        idx = -1;
        if (tile == "中") { idx = 0; return true; }
        if (tile == "发") { idx = 1; return true; }
        if (tile == "白") { idx = 2; return true; }
        return false;
    }

    private void HandleWin(Player winner, bool selfDraw)
    {
        int winnerIndex = _players.IndexOf(winner);
        int shooterIndex = selfDraw ? -1 : _lastDiscardPlayer;
        // adjust money first so settlement data is available to the rendered frame
        AdjustMoney(winnerIndex, shooterIndex, selfDraw);
        RenderWinScreen(winner, selfDraw, shooterIndex);
        WaitNextRound();
    }

    private void ShowAiWin(Player winner, bool selfDraw)
    {
        int winnerIndex = _players.IndexOf(winner);
        int shooterIndex = selfDraw ? -1 : _lastDiscardPlayer;
        AdjustMoney(winnerIndex, shooterIndex, selfDraw);
        RenderWinScreen(winner, selfDraw, shooterIndex);
        WaitNextRound();
    }

    private void RenderWinScreen(Player winner, bool selfDraw, int shooterIndex)
    {
        // Build and show local frame
        string localFrame = BuildWinFrame(_localPlayerIndex, winner, selfDraw, shooterIndex);
        ResetFrame(clearConsole: true);
        WriteFrame(localFrame);

        if (_lanHostMode)
        {
            foreach (var client in _remoteClients)
            {
                try
                {
                    var clientFrame = BuildWinFrame(client.Key, winner, selfDraw, shooterIndex);
                    client.Value.SendFrame(clientFrame);
                }
                catch
                {
                    HandleRemoteDisconnect(client.Key);
                }
            }

            if (_onlineHostMode)
            {
                SendOnlineFrameToJoinedSeats(seat => BuildWinFrame(seat, winner, selfDraw, shooterIndex), clear: true);
            }
        }
    }

    private string BuildWinFrame(int viewerIndex, Player winner, bool selfDraw, int shooterIndex)
    {
        int winnerIndex = _players.IndexOf(winner);
        var sb = new StringBuilder();

        sb.AppendLine($"【{FormatSeatLabelWithName(viewerIndex, winnerIndex)}】胡牌！");
        if (!selfDraw && shooterIndex >= 0 && shooterIndex < _players.Count && _lastDiscardTile != null)
        {
            sb.AppendLine($"【{FormatSeatLabelWithName(viewerIndex, shooterIndex)}】打出 \u001b[31m【{_lastDiscardTile}】\u001b[0m 点炮。");
        }
        else if (selfDraw)
        {
            sb.AppendLine("自摸胡牌。");
        }
        sb.AppendLine();

        // separator and a blank line before settlement detail
        sb.AppendLine("--------------------------------------------");
        sb.AppendLine();

        for (int i = 0; i < _players.Count; i++)
        {
            sb.AppendLine();
            var label = FormatSeatLabelWithName(viewerIndex, i);
            var tiles = new List<string>(_players[i].Hand);
            string? highlightTile = null;
            if (i == winnerIndex && !selfDraw && _lastDiscardTile != null)
            {
                tiles.Add(_lastDiscardTile);
                highlightTile = _lastDiscardTile;
            }
            var display = BuildHandDisplay(tiles, highlightTile);
            sb.Append($"{label}：{display}");

            // Append melds in compact form e.g.  【吃】: [七万] [八万] [九万]
            if (_players[i].Melds.Count > 0)
            {
                sb.Append("  ");
                var meldParts = new List<string>();
                foreach (var meld in _players[i].Melds)
                {
                    var parts = meld.Split(':', 2);
                    var kind = parts.Length > 0 ? parts[0].Trim() : "";
                    var rest = parts.Length > 1 ? parts[1].Trim() : "";
                    // extract tiles tokens and wrap with brackets
                    var tokens = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(t => t.Trim()).Where(t => t.Length > 0).ToList();
                    if (tokens.Count == 0) continue;
                    string kindShort = kind.Split(' ')[0];
                            var wrapped = string.Join(' ', tokens.Select(t => "[" + FormatTileForDisplay(t) + "]"));
                    meldParts.Add($"【{kindShort}】: {wrapped}");
                }
                if (meldParts.Count > 0) sb.Append(string.Join(' ', meldParts));
            }

            sb.AppendLine();
        } sb.AppendLine();

        // blank line after settlement detail
        sb.AppendLine();

        if (_lastSettlementDeltas != null && _lastSettlementDeltas.Length == _players.Count)
        {
            var settlement = new StringBuilder();
            for (int i = 0; i < _players.Count; i++)
            {
                if (i > 0) settlement.Append("  ");
                string sign = _lastSettlementDeltas[i] >= 0 ? "+" : string.Empty;
                settlement.Append($"{FormatSeatLabelWithName(viewerIndex, i)}：{sign}{_lastSettlementDeltas[i]}元");
            }
            sb.AppendLine(settlement.ToString());
        }

        if (_playerBroke)
        {
            sb.AppendLine();
            sb.AppendLine("玩家资金已为 0，按空格返回主界面");
        }

        sb.AppendLine();
        sb.AppendLine(_playerBroke ? "按空格返回主界面" : "按任意键继续，ESC 返回菜单");
        return sb.ToString();
    }

    private string BuildHandDisplay(List<string> tiles, string? highlightTile)
    {
        if (tiles.Count == 0) return "(无)";
        var sorted = SortTilesForDisplay(tiles);
        var sb = new StringBuilder();
        bool highlighted = false;
        foreach (var tile in sorted)
        {
            if (!highlighted && highlightTile != null && tile == highlightTile)
            {
                sb.Append(" \u001b[31m[").Append(FormatTileForDisplay(tile)).Append("]\u001b[0m");
                highlighted = true;
            }
            else
            {
                sb.Append(" [").Append(FormatTileForDisplay(tile)).Append(']');
            }
        }
        return sb.ToString().TrimStart();
    }

    private List<string> SortTilesForDisplay(List<string> tiles)
    {
        return tiles.OrderBy(t => GetTileSortKey(t)).ToList();
    }

    private (int category, int subOrder, int number) GetTileSortKey(string tile)
    {
        if (ParseNumbered(tile, out var suit, out var number))
        {
            int suitIndex = Array.IndexOf(Player.SuitOrder, suit);
            return (0, suitIndex >= 0 ? suitIndex : 0, number);
        }

        var winds = new[] { "东风", "南风", "西风", "北风" };
        int windIndex = Array.IndexOf(winds, tile);
        if (windIndex >= 0) return (1, windIndex, 0);

        var dragons = new[] { "中", "发", "白" };
        int dragonIndex = Array.IndexOf(dragons, tile);
        if (dragonIndex >= 0) return (2, dragonIndex, 0);

        int flowerIndex = Array.IndexOf(Player.Flowers, tile);
        if (flowerIndex >= 0) return (3, flowerIndex, 0);

        return (9, 0, 0);
    }

    private void AppendTiles(StringBuilder sb, List<string> tiles, int perLine = 12)
    {
        for (int i = 0; i < tiles.Count; i++)
        {
            if (i > 0 && i % perLine == 0) sb.AppendLine();
            sb.Append('[').Append(FormatTileForDisplay(tiles[i])).Append(']').Append(' ');
        }
        sb.AppendLine();
    }

    private string FormatMeld(string meld)
    {
        if (string.IsNullOrWhiteSpace(meld)) return meld;
        var parts = meld.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return meld;
        var sb = new StringBuilder();
        sb.Append(parts[0]);
        for (int i = 1; i < parts.Length; i++)
        {
            sb.Append(' ').Append('[').Append(FormatTileForDisplay(parts[i])).Append(']');
        }
        return sb.ToString();
    }

    private void AdjustMoney(int winnerIndex, int shooterIndex, bool selfDraw)
    {
        const int baseMoney = 1;
        bool winnerIsDealer = winnerIndex == _dealerIndex;
        bool shooterIsDealer = shooterIndex == _dealerIndex;
        bool dealerInvolved = winnerIsDealer || shooterIsDealer;

        _playerBroke = false;
        var deltas = new int[_players.Count];

        int totalGain = 0;
        for (int i = 0; i < _players.Count; i++)
        {
            if (i == winnerIndex) continue;

            int pay = selfDraw ? baseMoney : (i == shooterIndex ? baseMoney * 2 : baseMoney);
            if (selfDraw && winnerIsDealer) pay *= 2;
            if (!selfDraw && dealerInvolved) pay *= 2;

            _players[i].Money -= pay;
            deltas[i] -= pay;
            totalGain += pay;
        }

        _players[winnerIndex].Money += totalGain;
        deltas[winnerIndex] += totalGain;

        _lastSettlementLines = new List<string>();
        for (int i = 0; i < _players.Count; i++)
        {
            string sign = deltas[i] >= 0 ? "+" : string.Empty;
            _lastSettlementLines.Add($"{_players[i].Name} {sign}{deltas[i]}元");
        }
        _lastSettlementDeltas = deltas;

        for (int i = 0; i < _players.Count; i++)
        {
            if (_players[i].IsHuman)
            {
                if (_players[i].Money <= 0) _playerBroke = true;
                continue;
            }

            if (_players[i].Money <= 0)
            {
                _players[i].Money = 50;
                _lastSettlementLines.Add($"{_players[i].Name} 贷款恢复到50元");
            }
        }
    }

    private void WaitNextRound()
    {
        if (_playerBroke)
        {
            if (_lanHostMode)
            {
                foreach (var client in _remoteClients.Values)
                {
                    client.SendLine("INPUT");
                    while (client.TryReadLine(out var line))
                    {
                        if (line != null && line.StartsWith("KEY|", StringComparison.Ordinal))
                        {
                            break;
                        }
                    }
                }
            }
            while (true)
            {
                if (!TryReadKey(out var key)) { _goMenuAfterRound = true; return; }
                if (key.Key == ConsoleKey.Spacebar)
                {
                    _goMenuAfterRound = true;
                    return;
                }
            }
        }

        if (!TryReadKey(out var k)) { _goMenuAfterRound = true; return; }
        if (k.Key == ConsoleKey.Escape) _goMenuAfterRound = true;
    }
}

class ClientConnection
{
    private readonly TcpClient _client;
    private readonly StreamReader _reader;
    private readonly StreamWriter _writer;
    private bool _closed;

    public ClientConnection(TcpClient client)
    {
        _client = client;
        var stream = client.GetStream();
        _reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        _writer = new StreamWriter(stream, Encoding.UTF8) { AutoFlush = true };
    }

    public void SendLine(string line) => _writer.WriteLine(line);

    public void SendFrame(string frame)
    {
        string payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(frame));
        try
        {
            SendLine($"FRAME|{payload}");
        }
        catch
        {
            // If sending fails, ensure connection is closed and swallow to avoid crashing callers
            Close();
        }
    }

    // Send a frame and indicate the receiver should clear before drawing.
    public void SendFrameWithClear(string frame)
    {
        string payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(frame));
        try
        {
            SendLine($"FRAME_CLEAR|{payload}");
        }
        catch
        {
            Close();
        }
    }

    public bool TryReadLine(out string? line)
    {
        line = null;
        if (_closed) return false;
        try
        {
            line = _reader.ReadLine();
            if (line == null) { Close(); return false; }
            return true;
        }
        catch
        {
            Close();
            line = null;
            return false;
        }
    }

    public bool TryReadLineWithTimeout(int timeoutMs, out string? line)
    {
        line = null;
        if (_closed) return false;

        int oldTimeout = 0;
        try { oldTimeout = _client.ReceiveTimeout; } catch { }
        try { _client.ReceiveTimeout = timeoutMs; } catch { }

        try
        {
            line = _reader.ReadLine();
            if (line == null) { Close(); return false; }
            return true;
        }
        catch (IOException ex) when (ex.InnerException is SocketException se && se.SocketErrorCode == SocketError.TimedOut)
        {
            line = null;
            return true;
        }
        catch
        {
            Close();
            line = null;
            return false;
        }
        finally
        {
            try { _client.ReceiveTimeout = oldTimeout; } catch { }
        }
    }

    public void Close()
    {
        if (_closed) return;
        _closed = true;
        try { _client.Close(); } catch { }
        try { _reader.Dispose(); } catch { }
        try { _writer.Dispose(); } catch { }
    }
}

class Player
{
    public string Name { get; }
    public bool IsHuman { get; set; }
    public List<string> Hand { get; } = new();
    public List<string> Discards { get; } = new();
    public List<string> Melds { get; } = new();
    public int Money { get; set; } = 50;
    public bool PreserveOrder { get; set; }
    public List<bool> FaceDown { get; } = new();

    public Player(string name, bool isHuman)
    {
        Name = name;
        IsHuman = isHuman;
    }

    public void Draw(List<string> deck, bool appendAsNew = false)
    {
        if (deck.Count == 0) return;
        var tile = deck[^1];
        deck.RemoveAt(deck.Count - 1);
        if (appendAsNew)
        {
            // keep the new tile at the rightmost position and mark face-down state
            Hand.Add(tile);
            FaceDown.Add(false);
        }
        else if (PreserveOrder)
        {
            int insertIndex = Hand.FindIndex(h => CompareTile(tile, h) < 0);
            if (insertIndex < 0) insertIndex = Hand.Count;
            Hand.Insert(insertIndex, tile);
            FaceDown.Insert(insertIndex, false);
        }
        else
        {
            Hand.Add(tile);
            FaceDown.Add(false);
            SortHand();
        }
    }

    public string DiscardRandom(Random random)
    {
        if (Hand.Count == 0) return string.Empty;
        int idx = random.Next(Hand.Count);
        var tile = Hand[idx];
        Hand.RemoveAt(idx);
        if (idx < FaceDown.Count) FaceDown.RemoveAt(idx);
        Discards.Add(tile);
        return tile;
    }

    public string DiscardForAi(Random random)
    {
        if (Hand.Count == 0) return string.Empty;

        var nonWild = Hand.Where(t => !IsWild(t)).ToList();
        string tile;
        if (nonWild.Count > 0)
        {
            tile = nonWild[random.Next(nonWild.Count)];
        }
        else
        {
            tile = Hand[random.Next(Hand.Count)];
        }

        int idx = Hand.IndexOf(tile);
        Hand.RemoveAt(idx);
        if (idx < FaceDown.Count) FaceDown.RemoveAt(idx);
        Discards.Add(tile);
        return tile;
    }

    public string DiscardAt(int index)
    {
        if (index < 0 || index >= Hand.Count) return string.Empty;
        var tile = Hand[index];
        Hand.RemoveAt(index);
        if (index < FaceDown.Count) FaceDown.RemoveAt(index);
        Discards.Add(tile);
        return tile;
    }

    public void SortHand()
    {
        var paired = Hand.Select((t, i) => (Tile: t, FaceDown: i < FaceDown.Count && FaceDown[i])).ToList();
        paired.Sort((a, b) => CompareTile(a.Tile, b.Tile));
        Hand.Clear();
        FaceDown.Clear();
        foreach (var pair in paired)
        {
            Hand.Add(pair.Tile);
            FaceDown.Add(pair.FaceDown);
        }
    }

    public static readonly string[] SuitOrder = { "万", "条", "饼" };
    public static readonly Dictionary<string, int> NumberMap = new()
    {
        { "一", 1 }, { "二", 2 }, { "三", 3 }, { "四", 4 }, { "五", 5 }, { "六", 6 }, { "七", 7 }, { "八", 8 }, { "九", 9 }
    };
    private static readonly Dictionary<string, int> WindMap = new()
    {
        { "东风", 0 }, { "南风", 1 }, { "西风", 2 }, { "北风", 3 }
    };
    private static readonly Dictionary<string, int> DragonMap = new()
    {
        { "中", 0 }, { "发", 1 }, { "白", 2 }
    };
    public static readonly string[] Flowers = { "梅", "兰", "竹", "菊", "春", "夏", "秋", "冬" };

    // 新增：将 IsWild 放入 Player 类，以便在 Player 的方法中使用
    public static bool IsWild(string tile) => Flowers.Contains(tile);

    private static int CompareTile(string a, string b)
    {
        ParseTile(a, out var ca, out var sa, out var na);
        ParseTile(b, out var cb, out var sb, out var nb);

        if (ca != cb) return ca.CompareTo(cb);
        if (sa != sb) return sa.CompareTo(sb);
        return na.CompareTo(nb);
    }

    private static void ParseTile(string tile, out int category, out int subOrder, out int number)
    {
        // category: 0 numbered, 1 wind, 2 dragon, 3 flower, 4 others
        category = 4;
        subOrder = 0;
        number = 0;

        if (tile.Length >= 2 && NumberMap.TryGetValue(tile[..1], out var num))
        {
            var suit = tile[^1].ToString();
            var suitIndex = Array.IndexOf(SuitOrder, suit);
            if (suitIndex >= 0)
            {
                category = 0;
                subOrder = suitIndex;
                number = num;
                return;
            }
        }

        if (WindMap.TryGetValue(tile, out var wind))
        {
            category = 1;
            subOrder = wind;
            return;
        }

        if (DragonMap.TryGetValue(tile, out var dragon))
        {
            category = 2;
            subOrder = dragon;
            return;
        }

        int flowerIndex = Array.IndexOf(Flowers, tile);
        if (flowerIndex >= 0)
        {
            category = 3;
            subOrder = flowerIndex;
        }
    }
}
enum HumanCommand
{
    Played,
    BackToMenu,
    Hu
}

enum ClaimResult
{
    Pass,
    Claimed,
    Hu,
    BackToMenu
}

enum ClaimType
{
    Chi,
    Peng,
    Gang
}

sealed class NetState
{
    public int ViewerIndex { get; set; }
    public bool IsDealing { get; set; }
    public int? CurrentTurnIndex { get; set; }
    public string? LastDiscardTile { get; set; }
    public int LastDiscardPlayer { get; set; }
    public int PrevDiscardPlayer { get; set; }
    public Dictionary<int, bool> ShowLastDiscardHighlightByViewer { get; set; } = new();
    public Dictionary<int, int> LastDrawnIndexByPlayer { get; set; } = new();
    public Dictionary<int, int> CursorByPlayer { get; set; } = new();
    public Dictionary<int, bool> ReadyByPlayer { get; set; } = new();
    public HashSet<int> MeldHighlighted { get; set; } = new();
    public Dictionary<int, int> LastPlayCounterByViewer { get; set; } = new();
    public Dictionary<int, int> MeldEventCounterByOwner { get; set; } = new();
    public Dictionary<int, List<string>> PendingClaimTilesByPlayer { get; set; } = new();
    public List<string>? HighlightClaimTiles { get; set; }
    public List<int>? ClaimSelectedIndices { get; set; }
    public int? ClaimingPlayerIndex { get; set; }
    public List<NetPlayer> Players { get; set; } = new();
    public string? Status { get; set; }
}

sealed class NetPlayer
{
    public string Name { get; set; } = "";
    public bool IsHuman { get; set; }
    public int Money { get; set; }
    public List<string> Discards { get; set; } = new();
    public List<string> Melds { get; set; } = new();
    public int HandCount { get; set; }
    public List<string>? Hand { get; set; }
    public List<bool>? FaceDown { get; set; }
}

sealed class OnlineSession
{
    public OnlineSession(StreamReader reader, StreamWriter writer, bool isHost, string room)
    {
        Reader = reader;
        Writer = writer;
        IsHost = isHost;
        Room = room;
    }

    public StreamReader Reader { get; }
    public StreamWriter Writer { get; }
    public bool IsHost { get; }
    public string Room { get; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(NetState))]
[JsonSerializable(typeof(NetPlayer))]
sealed partial class NetJsonContext : JsonSerializerContext
{
}
