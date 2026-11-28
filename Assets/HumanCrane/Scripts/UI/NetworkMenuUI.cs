using Unity.Netcode;
using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// Connection + pause menu drawn with IMGUI:
    ///  - not connected: your name (required, saved on this PC), Host a game (get a room code) / Join with a room
    ///    code, plus a same-PC test mode
    ///  - signing in / creating / looking up a room, and connecting: progress + cancel
    ///  - in game with the cursor free (Esc): resume, room code, player list, host challenge controls, disconnect,
    ///    and the sound + voice chat settings panel
    ///  - in an online game: a small room-code badge in the bottom-right corner
    /// </summary>
    public class NetworkMenuUI : MonoBehaviour
    {
        const float ReferenceHeight = 1080f;
        const string CodeControl = "RoomCode";
        const string NameControl = "PlayerName";

        string codeText = "";
        string nameText;      // loaded from PlayerPrefs on first draw
        string nameError = "";
        float copiedUntil;
        float scale = 1f;
        float screenW = 1920f;
        GUIStyle title, label, small, smallCenter, wrap, button, smallButton, codeField, nameField, codeLabel, badgeCode;

        void OnGUI()
        {
            GUI.depth = -10; // draw menus above the HUD
            EnsureStyles();
            scale = Screen.height / ReferenceHeight;
            screenW = Screen.width / scale;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));

            NetworkManager nm = NetworkManager.Singleton;
            NetworkSessionManager session = NetworkSessionManager.Instance;

            if (nm == null || session == null)
            {
                GUI.Label(new Rect(20f, 20f, 900f, 40f), "Missing NetworkManager or NetworkSessionManager in the scene.", label);
            }
            else if (session.IsBusy)
            {
                DrawWaiting(session.BusyText, session);
            }
            else if (!nm.IsServer && !nm.IsClient)
            {
                DrawConnectPanel(session);
            }
            else if (nm.IsClient && !nm.IsServer && !nm.IsConnectedClient)
            {
                DrawWaiting(session.Kind == NetworkSessionManager.SessionKind.Online
                    ? $"Joining room {session.JoinCode}"
                    : "Joining the same-PC test host", session);
            }
            else
            {
                if (!LocalInput.Instance.GameplayEnabled) DrawPauseMenu(nm, session);
                DrawRoomBadge(session);
            }

            GUI.matrix = Matrix4x4.identity;
        }

        void DrawConnectPanel(NetworkSessionManager session)
        {
            if (nameText == null) nameText = PlayerProfile.SavedName;
            bool hasError = !string.IsNullOrEmpty(session.LastDisconnectReason);
            bool hasNameError = !string.IsNullOrEmpty(nameError);
            float height = 652f + (hasError ? 60f : 0f) + (hasNameError ? 30f : 0f);
            var panel = new Rect(screenW * 0.5f - 330f, ReferenceHeight * 0.5f - height * 0.5f, 660f, height);
            Box(panel, new Color(0f, 0f, 0f, 0.8f));
            float x = panel.x + 40f;
            float w = panel.width - 80f;
            float y = panel.y + 26f;

            GUI.Label(new Rect(x, y, w, 60f), "HUMAN CRANE", title);
            y += 58f;
            GUI.Label(new Rect(x, y, w, 30f), "No crane? No problem. Your friends are the crane.", small);
            y += 50f;

            // Your name: shown to your teammates (name tag, player list, radio, ropes). Saved for next time.
            GUI.Label(new Rect(x, y, 150f, 56f), "Your name", label);
            GUI.SetNextControlName(NameControl);
            string typed = PlayerProfile.FilterTyping(GUI.TextField(new Rect(x + 150f, y, w - 150f, 56f), nameText,
                                                                    PlayerProfile.MaxNameLength, nameField));
            if (typed != nameText)
            {
                nameText = typed;
                nameError = "";
            }
            y += 64f;
            if (hasNameError)
            {
                Color old = GUI.color;
                GUI.color = new Color(1f, 0.55f, 0.45f);
                GUI.Label(new Rect(x + 150f, y - 4f, w - 150f, 28f), nameError, small);
                GUI.color = old;
                y += 30f;
            }
            y += 8f;

            if (GUI.Button(new Rect(x, y, w, 64f), "HOST A GAME", button) && CommitName()) session.HostOnline();
            y += 70f;
            GUI.Label(new Rect(x, y, w, 28f), "You'll get a room code to send to your friends.", smallCenter);
            y += 46f;

            var divider = new Color(1f, 1f, 1f, 0.25f);
            Box(new Rect(x, y + 14f, w * 0.5f - 100f, 1f), divider);
            Box(new Rect(x + w * 0.5f + 100f, y + 14f, w * 0.5f - 100f, 1f), divider);
            GUI.Label(new Rect(x, y, w, 28f), "or join a friend", smallCenter);
            y += 44f;

            // Enter in the code box joins (checked before the text field consumes the key).
            Event e = Event.current;
            bool enterPressed = e.type == EventType.KeyDown && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter)
                                && GUI.GetNameOfFocusedControl() == CodeControl;
            if (enterPressed) e.Use();

            GUI.Label(new Rect(x, y, 150f, 56f), "Room code", label);
            GUI.SetNextControlName(CodeControl);
            codeText = NetworkSessionManager.NormalizeCode(GUI.TextField(new Rect(x + 150f, y, 250f, 56f), codeText ?? "",
                                                                      NetworkSessionManager.MaxCodeLength, codeField));
            if (GUI.Button(new Rect(x + 412f, y, w - 412f, 56f), "Paste", smallButton))
            {
                codeText = NetworkSessionManager.NormalizeCode(GUIUtility.systemCopyBuffer);
            }
            y += 68f;

            if ((GUI.Button(new Rect(x, y, w, 64f), "JOIN", button) || enterPressed) && CommitName()) session.JoinOnline(codeText);
            y += 80f;

            if (hasError)
            {
                Color old = GUI.color;
                GUI.color = new Color(1f, 0.55f, 0.45f);
                GUI.Label(new Rect(x, y, w, 56f), session.LastDisconnectReason, wrap);
                GUI.color = old;
                y += 60f;
            }

            GUI.Label(new Rect(x, y, w, 26f), "Both players need internet. Keep the host's game open while others join.", small);
            y += 40f;

            GUI.Label(new Rect(x, y, 300f, 36f), "Same-PC test (no internet):", small);
            float half = (w - 300f - 10f) * 0.5f;
            if (GUI.Button(new Rect(x + 300f, y, half, 36f), "Host", smallButton) && CommitName()) session.HostLocalTest();
            if (GUI.Button(new Rect(x + 310f + half, y, half, 36f), "Join", smallButton) && CommitName()) session.JoinLocalTest();
        }

        /// <summary>Saves the typed name before hosting / joining. A name is required.</summary>
        bool CommitName()
        {
            string name = PlayerProfile.Sanitize(nameText);
            if (name.Length == 0)
            {
                nameError = "Type your name first";
                GUI.FocusControl(NameControl);
                FeedbackFX.PlayError();
                return false;
            }
            nameText = name;
            nameError = "";
            PlayerProfile.SavedName = name;
            return true;
        }

        void DrawWaiting(string text, NetworkSessionManager session)
        {
            var panel = new Rect(screenW * 0.5f - 280f, ReferenceHeight * 0.5f - 90f, 560f, 180f);
            Box(panel, new Color(0f, 0f, 0f, 0.8f));
            int dots = 1 + (int)(Time.unscaledTime * 2f) % 3;
            GUI.Label(new Rect(panel.x + 30f, panel.y + 24f, panel.width - 60f, 40f), text + new string('.', dots), label);
            if (GUI.Button(new Rect(panel.x + panel.width * 0.5f - 100f, panel.y + 96f, 200f, 52f), "Cancel", button)) session.Cancel();
        }

        void DrawPauseMenu(NetworkManager nm, NetworkSessionManager session)
        {
            ChallengeManager manager = ChallengeManager.Instance;
            int challengeCount = manager != null ? manager.ChallengeCount : 0;
            bool online = session.Kind == NetworkSessionManager.SessionKind.Online && !string.IsNullOrEmpty(session.JoinCode);
            float height = 330f + (online ? 50f : 0f) + PlayerController.All.Count * 30f + (nm.IsServer ? 120f + challengeCount * 50f : 0f);

            var panel = new Rect(screenW - 420f, 150f, 400f, height);
            DrawVoicePanel(panel.x - 20f, panel.y);
            Box(panel, new Color(0f, 0f, 0f, 0.82f));
            float x = panel.x + 24f;
            float w = panel.width - 48f;
            float y = panel.y + 18f;

            GUI.Label(new Rect(x, y, w, 44f), "MENU", title);
            y += 54f;

            if (PlayerController.Local != null && GUI.Button(new Rect(x, y, w, 48f), "Resume (Esc)", button))
            {
                LocalInput.Instance.SetGameplayEnabled(true);
            }
            y += 62f;

            if (online)
            {
                GUI.Label(new Rect(x, y, w, 30f), "Room code (send it to your friends)", small);
                y += 30f;
                GUI.Label(new Rect(x, y, w - 110f, 46f), session.JoinCode, codeLabel);
                bool copied = Time.unscaledTime < copiedUntil;
                if (GUI.Button(new Rect(x + w - 100f, y + 3f, 100f, 40f), copied ? "Copied" : "Copy", smallButton))
                {
                    GUIUtility.systemCopyBuffer = session.JoinCode;
                    copiedUntil = Time.unscaledTime + 1.5f;
                }
                y += 52f;
            }
            else
            {
                GUI.Label(new Rect(x, y, w, 30f), nm.IsServer ? "Hosting a same-PC test" : "In a same-PC test", small);
                y += 32f;
            }

            foreach (PlayerController player in PlayerController.All)
            {
                string tags = (player.OwnerClientId == NetworkManager.ServerClientId ? "  (host)" : "") + (player.IsOwner ? "  (you)" : "");
                Color old = GUI.color;
                GUI.color = player.PlayerColor;
                GUI.Label(new Rect(x, y, w, 30f), player.DisplayName + tags, label);
                GUI.color = old;
                y += 30f;
            }
            y += 12f;

            if (nm.IsServer && manager != null && manager.IsSpawned)
            {
                GUI.Label(new Rect(x, y, w, 30f), "Challenges (host)", label);
                y += 36f;
                for (int i = 0; i < challengeCount; i++)
                {
                    Challenge challenge = manager.GetChallenge(i);
                    string name = challenge != null ? challenge.ChallengeName : "(missing)";
                    bool current = i == manager.CurrentIndex.Value;
                    if (GUI.Button(new Rect(x, y, w, 42f), (current ? "> " : "") + (i + 1) + ". " + name, button))
                    {
                        manager.HostSelect(i);
                        LocalInput.Instance.SetGameplayEnabled(true);
                    }
                    y += 50f;
                }

                string restartText = manager.Phase.Value == ChallengePhase.Waiting ? "Start challenge" : "Restart challenge";
                if (GUI.Button(new Rect(x, y, w, 48f), restartText, button))
                {
                    manager.HostRestart();
                    LocalInput.Instance.SetGameplayEnabled(true);
                }
                y += 62f;
            }

            if (GUI.Button(new Rect(x, y, w, 48f), nm.IsServer ? "Stop hosting" : "Disconnect", button))
            {
                session.StopSession();
            }
        }

        /// <summary>Room code in the bottom-right corner so the host can read it out while playing.</summary>
        void DrawRoomBadge(NetworkSessionManager session)
        {
            if (session.Kind != NetworkSessionManager.SessionKind.Online || string.IsNullOrEmpty(session.JoinCode)) return;

            var badge = new Rect(screenW - 330f, ReferenceHeight - 66f, 310f, 46f);
            Box(badge, new Color(0f, 0f, 0f, 0.55f));
            GUI.Label(new Rect(badge.x + 14f, badge.y, 110f, badge.height), "ROOM", small);
            GUI.Label(new Rect(badge.x + 80f, badge.y, 150f, badge.height), session.JoinCode, badgeCode);
            GUI.Label(new Rect(badge.x + 230f, badge.y, 70f, badge.height),
                      $"{PlayerController.All.Count}/{session.MaxPlayers}", small);
        }

        void DrawVoicePanel(float right, float top)
        {
            VoiceChat voice = VoiceChat.Instance;
            if (voice == null) return;

            bool activation = voice.Mode == VoiceChat.MicMode.VoiceActivated;
            const float width = 400f;
            var panel = new Rect(right - width, top, width, 620f + (activation ? 64f : 0f));
            Box(panel, new Color(0f, 0f, 0f, 0.82f));
            float x = panel.x + 24f;
            float w = panel.width - 48f;
            float y = panel.y + 18f;

            GUI.Label(new Rect(x, y, w, 44f), "SOUND", title);
            y += 54f;

            GUI.Label(new Rect(x, y, w, 26f), "Microphone (click to switch)", small);
            y += 28f;
            if (GUI.Button(new Rect(x, y, w, 40f), Shorten(voice.DeviceLabel, 30), smallButton)) voice.CycleDevice();
            y += 50f;

            string modeText = activation ? "Mode: open mic (voice activated)" : "Mode: push-to-talk (hold V)";
            if (GUI.Button(new Rect(x, y, w, 40f), modeText, smallButton))
            {
                voice.Mode = activation ? VoiceChat.MicMode.PushToTalk : VoiceChat.MicMode.VoiceActivated;
            }
            y += 50f;

            float half = (w - 10f) * 0.5f;
            if (GUI.Button(new Rect(x, y, half, 40f), voice.Muted ? "Unmute (M)" : "Mute (M)", smallButton)) voice.Muted = !voice.Muted;
            if (GUI.Button(new Rect(x + half + 10f, y, half, 40f), voice.MicTest ? "Stop mic test" : "Mic test", smallButton)) voice.MicTest = !voice.MicTest;
            y += 52f;

            // Live mic level, with the voice-activation threshold as a yellow marker.
            string meterText = !string.IsNullOrEmpty(voice.MicStatus) ? voice.MicStatus
                : voice.Muted && !voice.MicTest ? "Mic level (muted)"
                : voice.LocalTalking ? "Mic level - sending" : "Mic level";
            GUI.Label(new Rect(x, y, w, 26f), meterText, small);
            y += 28f;
            var meter = new Rect(x, y, w, 18f);
            Box(meter, new Color(0.15f, 0.15f, 0.15f, 0.9f));
            Box(new Rect(meter.x, meter.y, meter.width * voice.LocalLevel, meter.height),
                voice.LocalTalking ? new Color(0.45f, 1f, 0.5f) : new Color(0.7f, 0.7f, 0.7f));
            if (activation) Box(new Rect(meter.x + meter.width * voice.Sensitivity - 1.5f, meter.y - 4f, 3f, meter.height + 8f), new Color(1f, 0.85f, 0.3f));
            y += 30f;

            if (activation)
            {
                float sensitivity = Slider(ref y, x, w, "Activation threshold (yellow line)", voice.Sensitivity, 0.05f, 0.95f);
                if (sensitivity != voice.Sensitivity) voice.Sensitivity = sensitivity;
            }
            float gain = Slider(ref y, x, w, $"Mic boost  x{voice.MicGain:0.0}", voice.MicGain, 0.25f, 4f);
            if (gain != voice.MicGain) voice.MicGain = gain;
            // Above 100% the voice is boosted (with a limiter so loud talkers don't crackle).
            float voiceVolume = Slider(ref y, x, w, $"Voice volume  {voice.VoiceVolume * 100f:0}%", voice.VoiceVolume, 0f, VoiceChat.MaxVolume);
            if (voiceVolume != voice.VoiceVolume) voice.VoiceVolume = voiceVolume;
            float radioVolume = Slider(ref y, x, w, $"Walkie-talkie volume  {voice.RadioVolume * 100f:0}%", voice.RadioVolume, 0f, VoiceChat.MaxVolume);
            if (radioVolume != voice.RadioVolume) voice.RadioVolume = radioVolume;
            float gameVolume = Slider(ref y, x, w, $"Game sounds (ropes, impacts)  {GameAudio.Volume * 100f:0}%", GameAudio.Volume, 0f, 1f);
            if (gameVolume != GameAudio.Volume) GameAudio.Volume = gameVolume;

            GUI.Label(new Rect(x, y, w, 26f), "Hold T: walkie-talkie to the whole team", small);
        }

        float Slider(ref float y, float x, float w, string text, float value, float min, float max)
        {
            GUI.Label(new Rect(x, y, w, 26f), text, small);
            y += 28f;
            float result = GUI.HorizontalSlider(new Rect(x, y + 4f, w, 20f), value, min, max);
            y += 36f;
            return result;
        }

        static string Shorten(string text, int max)
        {
            return string.IsNullOrEmpty(text) || text.Length <= max ? text : text.Substring(0, max - 3) + "...";
        }

        static void Box(Rect rect, Color color)
        {
            Color old = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = old;
        }

        void EnsureStyles()
        {
            if (label != null) return;
            label = new GUIStyle(GUI.skin.label) { fontSize = 22, alignment = TextAnchor.MiddleLeft };
            label.normal.textColor = Color.white;
            small = new GUIStyle(label) { fontSize = 18 };
            small.normal.textColor = new Color(0.85f, 0.85f, 0.85f);
            smallCenter = new GUIStyle(small) { alignment = TextAnchor.MiddleCenter };
            wrap = new GUIStyle(label) { fontSize = 19, wordWrap = true, alignment = TextAnchor.UpperLeft };
            title = new GUIStyle(label) { fontSize = 44, fontStyle = FontStyle.Bold };
            title.normal.textColor = new Color(1f, 0.8f, 0.25f);
            button = new GUIStyle(GUI.skin.button) { fontSize = 24, fontStyle = FontStyle.Bold };
            smallButton = new GUIStyle(GUI.skin.button) { fontSize = 18, fontStyle = FontStyle.Bold };
            codeField = new GUIStyle(GUI.skin.textField) { fontSize = 32, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            nameField = new GUIStyle(GUI.skin.textField) { fontSize = 28, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft };
            nameField.padding.left = 14;
            codeLabel = new GUIStyle(label) { fontSize = 36, fontStyle = FontStyle.Bold };
            codeLabel.normal.textColor = new Color(1f, 0.8f, 0.25f);
            badgeCode = new GUIStyle(label) { fontSize = 26, fontStyle = FontStyle.Bold };
            badgeCode.normal.textColor = new Color(1f, 0.8f, 0.25f);
        }
    }
}
