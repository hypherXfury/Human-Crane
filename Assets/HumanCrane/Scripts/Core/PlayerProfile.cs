using System.Globalization;
using System.Text;
using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// The local player's name: typed on the main menu and saved on this PC (PlayerPrefs).
    /// It travels to the host inside the connection request. The host cleans it up, makes it unique and shares it
    /// with everyone through <see cref="PlayerController.PlayerName"/>.
    /// </summary>
    public static class PlayerProfile
    {
        public const int MaxNameLength = 16;
        const int MaxPayloadBytes = 128;
        const string NameKey = "HumanCrane.PlayerName";

        /// <summary>The saved name, or "" if none was typed yet.</summary>
        public static string SavedName
        {
            get => Sanitize(PlayerPrefs.GetString(NameKey, ""));
            set
            {
                PlayerPrefs.SetString(NameKey, Sanitize(value));
                PlayerPrefs.Save();
            }
        }

        /// <summary>Shown for a player who has no name (e.g. a build from before names existed).</summary>
        public static string FallbackName(int playerIndex) => playerIndex >= 0 ? "Player " + (playerIndex + 1) : "Player";

        /// <summary>Light filter while typing: drops characters that can't be shown and caps the length. Keeps spaces.</summary>
        public static string FilterTyping(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            var builder = new StringBuilder(MaxNameLength);
            foreach (char c in raw)
            {
                if (builder.Length >= MaxNameLength) break;
                if (char.IsWhiteSpace(c)) builder.Append(' ');
                else if (IsAllowed(c)) builder.Append(c);
            }
            return builder.ToString();
        }

        /// <summary>Final form: allowed characters only, single spaces, trimmed, at most <see cref="MaxNameLength"/> characters. May be "".</summary>
        public static string Sanitize(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            var builder = new StringBuilder(MaxNameLength);
            bool pendingSpace = false;
            foreach (char c in raw)
            {
                if (char.IsWhiteSpace(c))
                {
                    pendingSpace = builder.Length > 0;
                    continue;
                }
                if (!IsAllowed(c)) continue;
                if (pendingSpace)
                {
                    if (builder.Length + 2 > MaxNameLength) break; // no room for the space and another character
                    builder.Append(' ');
                    pendingSpace = false;
                }
                if (builder.Length >= MaxNameLength) break;
                builder.Append(c);
            }
            return builder.ToString();
        }

        /// <summary>Connection payload sent to the host (UTF-8).</summary>
        public static byte[] EncodeName(string name) => Encoding.UTF8.GetBytes(Sanitize(name));

        /// <summary>Host side: reads a joining player's name from their connection payload. Never throws.</summary>
        public static string DecodeName(byte[] payload)
        {
            if (payload == null || payload.Length == 0) return "";
            int count = Mathf.Min(payload.Length, MaxPayloadBytes);
            return Sanitize(Encoding.UTF8.GetString(payload, 0, count)); // invalid bytes become U+FFFD and are dropped
        }

        static bool IsAllowed(char c)
        {
            // Surrogates (emoji) are dropped too: the UI font can't draw them, and it keeps every name
            // within the 61-byte network string (16 characters x 3 bytes at most).
            if (char.IsControl(c) || char.IsSurrogate(c) || c == '�') return false;
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.Format) return c == '‌' || c == '‍'; // invisible, except joiners
            return true;
        }
    }
}
