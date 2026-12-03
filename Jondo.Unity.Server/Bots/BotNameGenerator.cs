using System;
using System.Collections.Concurrent;
using System.Text;
using Jondo.Unity.Server.Managers;

namespace Jondo.Unity.Server.Bots
{
    /// <summary>
    /// The names of the simulated players when the operator asks for the random system: fantasy
    /// names built from syllables, never with «Jondobot» in them. The classic system keeps
    /// <see cref="SimulatedPlayers.NameOf"/>.
    /// </summary>
    /// <remarks>
    /// The client's naming rule is the shape of every name here: a capital, lower-case letters,
    /// and up to two hyphenated pieces. The banks are short enough to keep the longest result
    /// under the twenty characters the rule allows, and every candidate is checked before it is
    /// handed out; the character table is asked too, so two bots never ask for the same one.
    /// </remarks>
    internal static class BotNameGenerator
    {
        private static readonly string[] Start =
        {
            "Ae", "Al", "Ar", "Bel", "Bran", "Cae", "Cal", "Cor", "Dae", "Dal", "Dor", "Drak",
            "El", "Er", "Fae", "Fal", "Fen", "Gal", "Gor", "Hal", "Ily", "Is", "Jor", "Kae",
            "Kal", "Kar", "Kel", "Kor", "Lyr", "Mal", "Mar", "Mer", "Mir", "Mor", "Nol", "Nor",
            "Ny", "Or", "Pyr", "Rael", "Ren", "Ryn", "Sar", "Sel", "Sil", "Sol", "Syl", "Tal",
            "Tan", "Thal", "Thor", "Val", "Var", "Vel", "Vor", "Wen", "Zel", "Zor",
        };

        private static readonly string[] Middle =
        {
            "la", "le", "li", "lo", "ra", "re", "ri", "ro", "na", "ne", "ni", "no", "sa", "se",
            "si", "ta", "te", "ti", "va", "ve", "vi", "da", "de", "di", "ka", "ke", "ki", "ma",
            "me", "mi", "fa", "fe", "ga", "ge", "tha", "ria", "lia", "ven", "dan", "len",
        };

        private static readonly string[] End =
        {
            "n", "s", "r", "l", "th", "x", "k", "ne", "na", "ra", "la", "ia", "is", "os", "us",
            "en", "on", "an", "ar", "ir", "or", "el", "il", "yn", "ys", "eth", "iel", "ius",
        };

        /// <summary>The names handed out in this run, so two bots never draw the same one.</summary>
        private static readonly ConcurrentDictionary<string, byte> HandedOut = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>A name no character has and the client accepts; null only when the dice are broken.</summary>
        internal static string? Next(Random dice)
        {
            for (int tries = 0; tries < 1000; tries++)
            {
                string name = Draw(dice);
                if (name.Length is < CharacterNames.MinLength or > CharacterNames.MaxLength) continue;
                if (!CharacterNames.IsValid(name)) continue;
                if (DatabaseManager.CharacterNameTaken(name)) continue;
                if (HandedOut.TryAdd(name, 0)) return name;
            }
            return null;
        }

        /// <summary>Forgets the names this run handed out: the bots' wipe has just taken them.</summary>
        internal static void ForgetAll() => HandedOut.Clear();

        private static string Draw(Random dice)
        {
            var name = new StringBuilder();
            name.Append(Start[dice.Next(Start.Length)]);
            int middles = dice.Next(0, 3);
            for (int i = 0; i < middles; i++) name.Append(Middle[dice.Next(Middle.Length)]);
            name.Append(End[dice.Next(End.Length)]);

            if (dice.Next(10) == 0)
            {
                string tail = Start[dice.Next(Start.Length)].ToLowerInvariant() + Middle[dice.Next(Middle.Length)];
                if (name.Length + 1 + tail.Length <= CharacterNames.MaxLength)
                    name.Append('-').Append(tail);
            }
            return name.ToString();
        }
    }
}
