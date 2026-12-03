using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Jondo.Unity.Server.Network;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Jondo.Unity.Server.Bots
{
    /// <summary>
    /// The simulated players (<see cref="ServerSettings.SimulatedPlayers"/>): Jondobot-Aa,
    /// Jondobot-Ab... each an account of its own that comes in the way the client does -- a token,
    /// the connection server, a ticket, the character list, the world -- over a socket of its own,
    /// and then lives there (<see cref="SimulatedPlayer"/>).
    /// </summary>
    /// <remarks>
    /// Asked for on 2026-11-01: a variable number of bots that come and go, of random classes,
    /// named after their number, that walk, fight monsters now and then, gather, enrol
    /// in the Koliseo and fight there, and always accept a duel -- for a world that feels inhabited
    /// and to put the server under the load of that many players, "each with its own connection,
    /// as if it were a real player".
    ///
    /// So everything a bot does goes through its socket as the client's own messages, and the
    /// server cannot tell it from a player: the handlers, the broadcasts, the fights and the saving
    /// all run for it. What it reads to decide -- the monsters on its map, its fight's board -- it
    /// reads from the server's own state, as a client reads its screen.
    ///
    /// How many are in drifts between half of <see cref="ServerSettings.SimulatedPlayersMax"/> and
    /// all of it: one comes in or goes every few seconds, and each stays a while and then leaves,
    /// as players do. Their accounts and characters stay from one start to the next.
    /// </remarks>
    public static class SimulatedPlayers
    {
        /// <summary>
        /// The most the setting allows. The classic names run out after 18,252
        /// (two letters, then three); the server's own capacity is the real ceiling.
        /// </summary>
        public const int Most = 5000;

        /// <summary>A bot's character name: Jondobot- and its number in two letters, then three.</summary>
        public const string NamePrefix = "Jondobot-";

        /// <summary>What the bots were called before (JondoBot-001), which the naming rule refuses.</summary>
        private const string LegacyPrefix = "JondoBot-";

        private const string LoginPrefix = "jondobot-";

        private static readonly ConcurrentDictionary<int, SimulatedPlayer> _online = new();
        private static readonly ConcurrentDictionary<long, int> _accounts = new();
        private static readonly ConcurrentDictionary<int, byte> _ports = new();
        private static CancellationTokenSource? _stop;

        /// <summary>How often the window hears how many are in, at most.</summary>
        private static readonly TimeSpan Summary = TimeSpan.FromMinutes(5);

        /// <summary>How many are connected now.</summary>
        public static int Online => _online.Count;

        /// <summary>Whether an account is one of the bots'.</summary>
        public static bool IsSimulated(long accountId) => _accounts.ContainsKey(accountId);

        /// <summary>
        /// A bot's character name: Jondobot-Aa for the first, Jondobot-Ab, ... Jondobot-Zz for the
        /// 676th, and then Jondobot-Aaa onwards -- letters, not digits, which the character naming
        /// rule refuses (CharacterNames): JondoBot-001 was turned down at creation, and no bot
        /// entered the world.
        /// </summary>
        internal static string NameOf(int number)
        {
            int n = Math.Max(0, number - 1);
            if (n < 26 * 26)
                return $"{NamePrefix}{(char)('A' + n / 26)}{(char)('a' + n % 26)}";

            n -= 26 * 26;
            n %= 26 * 26 * 26;
            return $"{NamePrefix}{(char)('A' + n / (26 * 26))}" +
                   $"{(char)('a' + (n / 26) % 26)}{(char)('a' + n % 26)}";
        }

        /// <summary>The name a bot's character was made under before (JondoBot-001), still its own.</summary>
        internal static string LegacyNameOf(int number) => $"{LegacyPrefix}{number:D3}";

        /// <summary>
        /// The name a new bot character takes, in the system the operator chose: the classic
        /// Jondobot-Aa or a fantasy name with no prefix. Null when the random drawer finds none
        /// free, which the caller answers with the classic name.
        /// </summary>
        internal static string? NameForCharacter(int number, Random dice)
            => ServerSettings.Current.SimulatedPlayersNamingMode == 1
                ? BotNameGenerator.Next(dice)
                : NameOf(number);

        /// <summary>The account's nickname: a human name, not the character's own, for the account list.</summary>
        internal static string NicknameOf(int number, Random dice)
            => ServerSettings.Current.SimulatedPlayersNamingMode == 1
                ? BotNameGenerator.Next(dice) ?? NameOf(number)
                : NameOf(number);

        /// <summary>
        /// Clears every bot out of the world and out of both databases: accounts, characters and
        /// everything hanging off them (bank, market, alignment, ladder, jobs, items).
        /// </summary>
        /// <remarks>
        /// The accounts are found by their login (jondobot-NNN), which no player has, and the
        /// characters by those accounts and by the two name prefixes of older versions. The
        /// character ids are not retired, so a bot does not leave rows behind for whoever inherits
        /// the id; deleting the accounts is what stops a later bot from finding a half one.
        /// </remarks>
        internal static (int Accounts, int Characters) DeleteAll()
        {
            Stop();
            // The sockets are closed; give the sessions a moment to save and unregister before
            // their rows are taken away under them.
            for (int waited = 0; waited < 40; waited++)
            {
                if (!SessionRegistry.All().Any(session => _accounts.ContainsKey(session.AccountId))) break;
                Thread.Sleep(50);
            }
            var result = DatabaseManager.DeleteAllSimulatedPlayers();
            _accounts.Clear();
            try { Jondo.Unity.Server.Managers.Alignments.ForgetAll(); } catch { }
            try { BotNameGenerator.ForgetAll(); } catch { }
            try { Jondo.Unity.Server.Managers.MarketplaceListings.Initialize(); } catch { }
            try { Jondo.Unity.Server.Managers.KoliseoQueue.ForgetEverything(); } catch { }
            try { Jondo.Unity.Server.Managers.KoliseoOffers.ForgetEverything(); } catch { }
            try { Jondo.Unity.Server.Managers.Duels.ForgetEverything(); } catch { }
            Console.WriteLine($"[Bots] Every simulated player deleted: {result.Characters} character(s), {result.Accounts} account(s).");
            return result;
        }

        /// <summary>
        /// A socket to the server for a bot, its local port known before it connects: the server
        /// recognises the connection from its first line, and logs nothing of it
        /// (<see cref="IsBotSocket"/>). The port is let go with <see cref="Hangup"/>.
        /// </summary>
        internal static async Task<TcpClient> DialAsync(CancellationToken stop)
        {
            var tcp = new TcpClient(new IPEndPoint(IPAddress.Loopback, 0)) { NoDelay = true };
            int port = ((IPEndPoint)tcp.Client.LocalEndPoint!).Port;
            _ports[port] = 0;
            try
            {
                await tcp.ConnectAsync(IPAddress.Loopback, Program.gamePort, stop);
                return tcp;
            }
            catch
            {
                Hangup(tcp, port);
                throw;
            }
        }

        /// <summary>Closes a bot's socket and forgets its port, which the system may give anybody next.</summary>
        internal static void Hangup(TcpClient? tcp, int port = 0)
        {
            try
            {
                if (port == 0 && tcp?.Client?.LocalEndPoint is IPEndPoint local) port = local.Port;
            }
            catch (ObjectDisposedException) { }
            try { tcp?.Close(); } catch { }
            if (port != 0) _ports.TryRemove(port, out _);
        }

        private static readonly object JournalLock = new();

        /// <summary>
        /// A line of the bots' own journal, logs/simulated_players.log: an errand done, a bot that
        /// broke. The window hears nothing of them; this is where to look when one misbehaves.
        /// </summary>
        internal static void Journal(string text)
        {
            lock (JournalLock)
            {
                try
                {
                    System.IO.File.AppendAllText(System.IO.Path.Combine(Jondo.Unity.Launcher.Paths.LogsDir, "simulated_players.log"),
                                                 $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {text}{Environment.NewLine}");
                }
                catch { }
            }
        }

        /// <summary>Whether these characters are all bots: what happens among them alone is not logged.</summary>
        internal static bool OnlyBots(IEnumerable<long> characters)
        {
            bool any = false;
            foreach (long character in characters)
            {
                any = true;
                if (SessionRegistry.FindByCharacter(character) is not { Quiet: true }) return false;
            }
            return any;
        }

        /// <summary>Whether the other end of a server socket is one of the bots'.</summary>
        internal static bool IsBotSocket(EndPoint? remote)
            => remote is IPEndPoint ip && IPAddress.IsLoopback(ip.Address) && _ports.ContainsKey(ip.Port);

        /// <summary>Starts them, if the settings say so. Called once the services are listening.</summary>
        public static void Start(ServerSettings settings)
        {
            if (!settings.SimulatedPlayers || _stop != null) return;
            int capacity = Math.Max(1, settings.MaxPlayers);
            int ceiling = Math.Max(1, capacity - Math.Max(1, capacity / 10));
            int most = Math.Clamp(settings.SimulatedPlayersMax, 1, Math.Min(Most, ceiling));
            _stop = new CancellationTokenSource();
            var token = _stop.Token;
            Console.WriteLine($"[Bots] Simulated players on: up to {most} at once.");
            _ = Task.Run(() => LiveAsync(most, token));
        }

        /// <summary>Takes them all out of the world, on the way down.</summary>
        public static void Stop()
        {
            var stop = Interlocked.Exchange(ref _stop, null);
            if (stop == null) return;
            stop.Cancel();
            foreach (var bot in _online.Values) bot.Disconnect();
            _online.Clear();
        }

        /// <summary>
        /// The population: how many it wants drifts a step at a time between half the most and the
        /// most, and one bot comes in or leaves every few seconds until it is there.
        /// </summary>
        private static async Task LiveAsync(int most, CancellationToken token)
        {
            var dice = new Random();
            int fewest = Math.Max(1, (most + 1) / 2);
            int wanted = dice.Next(fewest, most + 1);
            int told = -1;
            var toldAt = DateTime.MinValue;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    foreach (var (number, gone) in _online.Where(b => b.Value.Finished).ToList())
                        _online.TryRemove(number, out _);

                    // Their own lines say nothing (ConsoleLogBuffer.QuietFromHere): a count, now and then.
                    if (_online.Count != told && DateTime.UtcNow - toldAt >= Summary)
                    {
                        told = _online.Count;
                        toldAt = DateTime.UtcNow;
                        Console.WriteLine($"[Bots] {told} simulated players in the world.");
                    }

                    if (dice.Next(8) == 0) wanted = Math.Clamp(wanted + dice.Next(-2, 3), fewest, most);

                    // The bots do not take the last places: a tenth of the server is kept for
                    // people, and never fewer than one session.
                    int capacity = Math.Max(1, ServerSettings.Current.MaxPlayers);
                    int reserved = Math.Max(1, capacity / 10);
                    int botCeiling = Math.Max(1, capacity - reserved);

                    if (_online.Count < wanted && SessionRegistry.Count < botCeiling)
                    {
                        var free = Enumerable.Range(1, most).Where(n => !_online.ContainsKey(n)).ToList();
                        if (free.Count > 0) Connect(free[dice.Next(free.Count)], token);
                    }
                    else if (_online.Count > wanted)
                    {
                        // Only the population controller takes one out early: a bot never leaves
                        // before the session length it drew, unless the world needs the room.
                        var staying = _online.Values.Where(b => !b.Leaving).ToList();
                        if (staying.Count > 0) staying[dice.Next(staying.Count)].LeaveSoon();
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Bots] The population tick failed: {ex.Message}");
                }

                try { await Task.Delay(TimeSpan.FromSeconds(dice.Next(2, 6)), token); }
                catch (OperationCanceledException) { return; }
            }
        }

        /// <summary>Bot number <paramref name="number"/> comes in: its account, then its own connection.</summary>
        private static void Connect(int number, CancellationToken token)
        {
            long account = AccountOf(number);
            if (account <= 0) return;
            var bot = new SimulatedPlayer(number, account);
            if (!_online.TryAdd(number, bot)) return;
            _ = Task.Run(() => bot.RunAsync(token));
        }

        /// <summary>
        /// The bot's account, made the first time: jondobot-NNN, a password nobody knows, and the
        /// bot's name as its nickname.
        /// </summary>
        internal static long AccountOf(int number)
        {
            string login = LoginPrefix + number.ToString("D3");
            long id = DatabaseManager.AccountIdOf(login);
            if (id <= 0)
            {
                string password = Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
                string nickname = NicknameOf(number, new Random(Guid.NewGuid().GetHashCode()));
                if (!DatabaseManager.RegisterNewAccount(login, password, nickname, "127.0.0.1", out string error))
                {
                    Console.WriteLine($"[Bots] The account of {NameOf(number)} could not be made: {error}");
                    return 0;
                }
                id = DatabaseManager.AccountIdOf(login);
            }
            if (id > 0) _accounts[id] = number;
            return id;
        }
    }
}
