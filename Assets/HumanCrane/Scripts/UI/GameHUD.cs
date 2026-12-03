using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// In-game HUD (GDD 8), drawn with IMGUI so no Canvas setup is needed:
    /// objective + timer + load damage + rope status, interaction prompts, held-rope tension meter,
    /// destination / ping / name-tag markers, toasts, tutorial hints, end screen and the F1 controls sheet.
    /// Load damage pops up where the load was hit ("CRUNCH! -15%"), and the current load's damage shows as a bar in the
    /// objective panel. The lift's long objective text shows for a few seconds when the lift starts, then folds away.
    /// </summary>
    public class GameHUD : MonoBehaviour
    {
        struct ToastMessage
        {
            public string Text;
            public Color Color;
            public float StartTime;
        }

        struct DamagePopup
        {
            public Vector3 World;
            public string Text;
            public Color Color;
            public float StartTime;
            public float Size;
        }

        const float ReferenceHeight = 1080f;
        const float ToastLifetime = 3f;
        const float PopupLifetime = 1.8f;
        /// <summary>Seconds the lift's objective sentence stays in the panel when the lift starts.</summary>
        const float ObjectiveSeconds = 12f;
        static readonly List<ToastMessage> toasts = new List<ToastMessage>();
        static readonly List<DamagePopup> popups = new List<DamagePopup>();

        static readonly Color Good = new Color(0.45f, 1f, 0.5f);
        static readonly Color Bad = new Color(1f, 0.4f, 0.3f);
        static readonly Color Neutral = new Color(0.9f, 0.9f, 0.9f);
        static readonly Color Panel = new Color(0f, 0f, 0f, 0.5f);
        static readonly Color BarBack = new Color(0.15f, 0.15f, 0.15f, 0.9f);

        static readonly string[] TutorialText =
        {
            "1/5  Walk to the load and press [E] on a yellow socket to attach a rope.",
            "2/5  Walk AWAY from the load until your rope goes tight. That is pulling!",
            "3/5  Hold [Right Mouse] to BRACE. While bracing, [W] winds your rope in and [S] pays it out.",
            "4/5  With a rope in hand, stand at a pulley post and press [E] to route it over the pulley.",
            "5/5  Hold [R] to let go of your rope.",
            "Now team up: get the load into the green zone!"
        };

        [SerializeField] bool showNameTags = true;

        bool showHelp;
        float helpHintUntil;
        ChallengePhase lastPhase = ChallengePhase.Waiting;
        double lastStartTime = -1.0;
        int tutorialStep;
        float tutorialTimer;
        int shownLift = -1;
        float objectiveUntil;

        float scale = 1f;
        float screenW = 1920f;
        GUIStyle label, labelBold, small, smallBold, smallCenter, title, wrap, centerBig, centerHuge, prompt, button, tinyWrap;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            toasts.Clear();
            popups.Clear();
        }

        // ================================================================== static API

        public static void Toast(string text, Color color)
        {
            toasts.Add(new ToastMessage { Text = text, Color = color, StartTime = Time.time });
            if (toasts.Count > 5) toasts.RemoveAt(0);
        }

        /// <summary>
        /// Every peer, when a load takes damage (client feedback: "show damage when it's hit or dropped"): a popup at
        /// the hit point, bigger and redder for harder hits. <paramref name="amount"/> is in damage points.
        /// </summary>
        public static void ShowLoadDamage(Load load, Vector3 world, float amount)
        {
            if (load == null) return;
            float percent = amount / Mathf.Max(1f, load.MaxDamage) * 100f;
            if (percent < 0.5f) return;
            bool hard = percent >= 10f;
            string word = load.IsFragile ? (hard ? "CRACK!" : "clink") : (hard ? "CRUNCH!" : "thud");
            float t = Mathf.Clamp01(percent / 30f);
            popups.Add(new DamagePopup
            {
                World = world,
                Text = $"{word}  -{percent:0}%",
                Color = Color.Lerp(new Color(1f, 0.75f, 0.25f), new Color(1f, 0.22f, 0.15f), t),
                StartTime = Time.time,
                Size = Mathf.Lerp(1f, 1.7f, t),
            });
            if (popups.Count > 8) popups.RemoveAt(0);
            if (load.IsFragile && hard) Toast($"The {load.DisplayName.ToLowerInvariant()} cracked! Gently!", Bad);
        }

        public static void ShowInteractionResult(InteractionResult result)
        {
            switch (result)
            {
                case InteractionResult.RopeAttached: Toast("Rope attached. Walk away to pull!", Good); break;
                case InteractionResult.RopeTied: Toast("Rope tied off", Good); break;
                case InteractionResult.RopeTaken: Toast("Rope end in hand", Good); break;
                case InteractionResult.RopeRouted: Toast("Rope routed over the pulley", Good); break;
                case InteractionResult.RopeUnrouted: Toast("Rope taken off the pulley", Neutral); break;
                case InteractionResult.RopeReleased: Toast("Rope released", Neutral); break;
                case InteractionResult.WinchStarted: Toast("Winch: [W] reel in, [S] pay out, [E] stop", Good); break;
                case InteractionResult.WinchStopped: Toast("Stopped operating the winch", Neutral); break;
                case InteractionResult.NoRopesLeft: Toast("No ropes left: release one first", Bad); FeedbackFX.PlayError(); break;
                case InteractionResult.TooFar: Toast("Too far away", Bad); FeedbackFX.PlayError(); break;
                case InteractionResult.Occupied: Toast("Already in use", Bad); FeedbackFX.PlayError(); break;
                case InteractionResult.SameObject: Toast("The rope is already on that object", Bad); FeedbackFX.PlayError(); break;
                case InteractionResult.RopeTooShort: Toast("The rope is too short to reach", Bad); FeedbackFX.PlayError(); break;
                case InteractionResult.PulleyFull: Toast("That pulley is full", Bad); FeedbackFX.PlayError(); break;
                case InteractionResult.NeedRopeForPulley: Toast("Hold a rope first (attach one with E)", Bad); FeedbackFX.PlayError(); break;
                case InteractionResult.NothingToRelease: Toast("Nothing to release", Neutral); break;
            }
        }

        // ================================================================== update

        void Update()
        {
            LocalInput input = LocalInput.Instance;
            if (input.HelpPressed) showHelp = !showHelp;

            ChallengeManager manager = ChallengeManager.Instance;
            if (manager == null || !manager.IsSpawned) return;

            ChallengePhase phase = manager.Phase.Value;
            if (phase != lastPhase)
            {
                // Free the mouse for the end-screen buttons; lock it again when a new run starts.
                if (phase == ChallengePhase.Completed || phase == ChallengePhase.Failed) input.SetGameplayEnabled(false);
                else if (phase == ChallengePhase.Running && PlayerController.Local != null) input.SetGameplayEnabled(true);
                lastPhase = phase;
            }

            if (manager.StartTime.Value != lastStartTime)
            {
                lastStartTime = manager.StartTime.Value;
                tutorialStep = 0;
                tutorialTimer = 0f;
                helpHintUntil = Time.time + 10f;
                objectiveUntil = Time.time + ObjectiveSeconds;
            }
            if (manager.CurrentLift.Value != shownLift)
            {
                shownLift = manager.CurrentLift.Value;
                objectiveUntil = Time.time + ObjectiveSeconds; // a new lift: say what it is for a moment
            }

            UpdateTutorial(manager, Time.deltaTime);
        }

        void UpdateTutorial(ChallengeManager manager, float dt)
        {
            Challenge challenge = manager.Current;
            PlayerController player = PlayerController.Local;
            if (challenge == null || !challenge.ShowTutorialHints || player == null || tutorialStep >= TutorialText.Length) return;

            Rope held = player.HeldRope;
            bool taut = held != null && held.State.Value != RopeState.Slack;
            switch (tutorialStep)
            {
                case 0:
                    if (held != null) AdvanceTutorial();
                    break;
                case 1:
                    tutorialTimer = taut ? tutorialTimer + dt : 0f;
                    if (tutorialTimer > 0.5f) AdvanceTutorial();
                    break;
                case 2:
                    tutorialTimer = taut && player.IsBracing ? tutorialTimer + dt : 0f;
                    if (tutorialTimer > 1f) AdvanceTutorial();
                    break;
                case 3:
                    if (RopePulley.All.Count == 0 || (held != null && held.Pulley != null)) AdvanceTutorial();
                    break;
                case 4:
                    if (held == null) AdvanceTutorial();
                    break;
                default:
                    tutorialTimer += dt;
                    if (tutorialTimer > 8f) AdvanceTutorial();
                    break;
            }
        }

        void AdvanceTutorial()
        {
            tutorialStep++;
            tutorialTimer = 0f;
            FeedbackFX.PlayConfirm();
        }

        // ================================================================== drawing

        void OnGUI()
        {
            NetworkManager nm = NetworkManager.Singleton;
            if (nm == null || !(nm.IsServer || nm.IsConnectedClient)) return; // NetworkMenuUI handles the rest

            EnsureStyles();
            scale = Screen.height / ReferenceHeight;
            screenW = Screen.width / scale;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));

            ChallengeManager manager = ChallengeManager.Instance;
            bool hasManager = manager != null && manager.IsSpawned;
            Camera cam = Camera.main;

            if (cam != null) DrawWorldMarkers(cam, hasManager ? manager : null);
            if (hasManager)
            {
                DrawObjectivePanel(manager);
                DrawRopePanel(manager);
            }
            if (cam != null) DrawDamagePopups(cam);
            DrawCrosshair();
            DrawPrompt(cam);
            DrawHeldRopeMeter();
            DrawVoice();
            DrawToasts();
            if (hasManager)
            {
                DrawTutorial(manager);
                DrawEndScreen(manager);
            }

            if (showHelp) DrawHelp();
            else if (Time.time < helpHintUntil) Shadow(new Rect(20f, ReferenceHeight - 40f, 400f, 30f), "F1: controls", small, Neutral);

            GUI.matrix = Matrix4x4.identity;
        }

        void DrawWorldMarkers(Camera cam, ChallengeManager manager)
        {
            if (showNameTags)
            {
                VoiceChat voice = VoiceChat.Instance;
                foreach (PlayerController player in PlayerController.All)
                {
                    if (player == PlayerController.Local) continue;
                    if (WorldToGui(cam, player.transform.position + Vector3.up * 2.3f, out Vector2 g))
                    {
                        Shadow(new Rect(g.x - 130f, g.y - 15f, 260f, 30f), player.DisplayName, smallCenter, player.PlayerColor);
                        if (voice != null && voice.IsTalking(player.OwnerClientId))
                        {
                            VoiceBars(new Rect(g.x - 20f, g.y - 36f, 40f, 16f), voice.GetLevel(player.OwnerClientId), player.PlayerColor);
                        }
                    }
                }
            }

            foreach (PingSystem.Ping ping in PingSystem.Active)
            {
                float life = 1f - (Time.time - ping.StartTime) / PingSystem.Lifetime;
                Color color = VisualUtil.WithAlpha(PlayerColors.Get(ping.PlayerIndex), Mathf.Clamp01(life * 2f));
                string who = PlayerController.NameForIndex(ping.PlayerIndex) ?? "Team";
                EdgeMarker(cam, ping.Position, who + " ping", color, 14f + 6f * Mathf.Sin(Time.time * 10f));
            }

            if (manager == null || manager.Phase.Value != ChallengePhase.Running) return;
            DeliveryZone currentZone = manager.CurrentZone;
            if (currentZone == null) return;

            Vector3 zone = currentZone.Center;
            PlayerController local = PlayerController.Local;
            string text = "DELIVER";
            if (local != null) text += $" {Vector3.Distance(local.transform.position, zone):0}m";
            EdgeMarker(cam, zone + Vector3.up * 0.5f, text, Good, 14f);
        }

        void DrawObjectivePanel(ChallengeManager manager)
        {
            Challenge challenge = manager.Current;
            if (challenge == null) return;

            bool crane = CraneRig.Instance != null;
            ChallengePhase phase = manager.Phase.Value;
            bool waitingForCrew = phase == ChallengePhase.Running && !manager.ClockRunning.Value;
            // The objective sentence: always on the old course; on a crane job only for a few seconds per lift (and while
            // the crew climbs on), so the screen isn't full of small text.
            bool showObjective = !crane || waitingForCrew || Time.time < objectiveUntil;
            Load load = manager.CurrentLoad;
            float delivery = manager.DeliveryProgress.Value;
            bool showDelivery = delivery > 0f && phase == ChallengePhase.Running;

            float height = 10f + 38f + (challenge.HasLifts ? 26f : 0f) + (showObjective ? 50f : 0f) + 30f
                           + (phase == ChallengePhase.Waiting || waitingForCrew ? 28f : 0f)
                           + (load != null ? 30f : 0f) + 30f + (showDelivery ? 26f : 0f) + 6f;
            var panel = new Rect(20f, 20f, 480f, height);
            Box(panel, Panel);
            float x = panel.x + 14f;
            float y = panel.y + 10f;
            float w = panel.width - 28f;

            Shadow(new Rect(x, y, w, 34f), $"{manager.CurrentIndex.Value + 1}/{manager.ChallengeCount}   {challenge.ChallengeName}", title, new Color(1f, 0.85f, 0.3f));
            y += 38f;
            if (challenge.HasLifts)
            {
                // A crane job: which lift, and what it is.
                int lift = Mathf.Clamp(manager.CurrentLift.Value, 0, challenge.LiftCount - 1);
                Shadow(new Rect(x, y, w, 26f), $"LIFT {lift + 1} OF {challenge.LiftCount}: {challenge.GetLiftName(lift).ToUpperInvariant()}",
                    labelBold, Color.white);
                y += 26f;
                if (showObjective)
                {
                    GUI.Label(new Rect(x, y, w, 48f), challenge.GetLiftObjective(lift), wrap);
                    y += 50f;
                }
            }
            else if (showObjective)
            {
                GUI.Label(new Rect(x, y, w, 50f), challenge.Objective, wrap);
                y += 50f;
            }

            float elapsed = manager.ElapsedTime;
            string limit = challenge.TimeLimit > 0f ? " / " + FormatTime(challenge.TimeLimit) : "";
            bool hurry = challenge.TimeLimit > 0f && challenge.TimeLimit - elapsed < 30f && phase == ChallengePhase.Running;
            Shadow(new Rect(x, y, w, 28f), $"Time {FormatTime(elapsed)}{limit}     Par {FormatTime(challenge.ParTime)}", labelBold, hurry ? Bad : Color.white);
            y += 30f;

            if (phase == ChallengePhase.Waiting)
            {
                Shadow(new Rect(x, y, w, 26f), "Waiting for the host to start (Esc menu)", small, Neutral);
                y += 28f;
            }
            else if (waitingForCrew)
            {
                bool blink = Mathf.Repeat(Time.time * 1.5f, 1f) > 0.3f;
                Shadow(new Rect(x, y, w, 26f), "Climb on to choose your parts: the clock starts then", smallBold,
                    blink ? new Color(1f, 0.85f, 0.3f) : Color.white);
                y += 28f;
            }

            // The load's damage (it also shows on the load itself, and pops up where it was hit).
            if (load != null)
            {
                float damage = load.DamagePercent;
                string name = load.DisplayName + (load.IsFragile ? " (FRAGILE)" : "");
                Shadow(new Rect(x, y, 220f, 26f), name, label, load.IsFragile ? new Color(1f, 0.8f, 0.4f) : Color.white);
                var bar = new Rect(x + 222f, y + 4f, w - 222f, 20f);
                Bar(bar, damage, Color.Lerp(new Color(1f, 0.75f, 0.25f), Bad, damage));
                Shadow(bar, damage > 0.004f ? $"{damage * 100f:0}% damage" : "no damage", smallCenter, Color.white);
                y += 30f;
            }

            if (!crane)
            {
                Shadow(new Rect(x, y, w, 26f),
                    $"Ropes {Rope.All.Count}/{challenge.RopeBudget}    Breaks {manager.RopeBreaks.Value}    Resets {manager.Resets.Value}    Team {manager.Contributors.Value}",
                    label, Color.white);
            }
            else
            {
                // The Tip-Over meter sits under the balance gauge (RigHUD). Here: resets and hits on protected things.
                string extra = $"Resets {manager.Resets.Value}";
                if (manager.ProtectedHits.Value > 0) extra += $"     Dents -{manager.ProtectedPenalty.Value}";
                Shadow(new Rect(x, y, w, 30f), extra, label, manager.ProtectedHits.Value > 0 ? Bad : Color.white);
            }
            y += 30f;

            if (showDelivery)
            {
                var bar = new Rect(x, y + 2f, w, 20f);
                Bar(bar, delivery, Good);
                Shadow(bar, "Placing the load... keep it still!", smallCenter, Color.white);
            }
        }

        /// <summary>Damage popups: rise from where the load was hit, then fade.</summary>
        void DrawDamagePopups(Camera cam)
        {
            for (int i = popups.Count - 1; i >= 0; i--)
            {
                DamagePopup popup = popups[i];
                float age = Time.time - popup.StartTime;
                if (age > PopupLifetime || age < 0f)
                {
                    popups.RemoveAt(i);
                    continue;
                }
                Vector3 world = popup.World + Vector3.up * (0.4f + age * 0.7f);
                if (!WorldToGui(cam, world, out Vector2 g)) continue;
                float pop = age < 0.12f ? Mathf.Lerp(1.8f, 1f, age / 0.12f) : 1f;
                float alpha = Mathf.Clamp01((PopupLifetime - age) / 0.6f);
                float size = popup.Size * pop;
                Matrix4x4 matrix = GUI.matrix;
                GUI.matrix = matrix * Matrix4x4.TRS(g, Quaternion.identity, new Vector3(size, size, 1f)) * Matrix4x4.TRS(-g, Quaternion.identity, Vector3.one);
                Shadow(new Rect(g.x - 160f, g.y - 18f, 320f, 36f), popup.Text, prompt, VisualUtil.WithAlpha(popup.Color, alpha));
                GUI.matrix = matrix;
            }
        }

        void DrawRopePanel(ChallengeManager manager)
        {
            if (Rope.All.Count == 0) return;
            RopeSystem system = RopeSystem.Instance;
            float breakForce = system != null ? system.BreakForce : 2400f;

            const float width = 470f;
            var panel = new Rect(screenW - width - 20f, 20f, width, 16f + Rope.All.Count * 34f);
            Box(panel, Panel);

            float y = panel.y + 8f;
            foreach (Rope rope in Rope.All)
            {
                Box(new Rect(panel.x + 10f, y + 7f, 18f, 18f), rope.BaseColor);

                RopeState state = rope.State.Value;
                bool blink = Mathf.Repeat(Time.time * 4f, 1f) > 0.5f;
                Color stateColor = state == RopeState.Slack ? Neutral : state == RopeState.Taut ? Color.white : (blink ? Bad : Color.white);
                string stateText = state == RopeState.Overloaded ? "OVERLOAD" : state == RopeState.Taut ? "TAUT" : "slack";
                // The rope is named after the player who attached it ("Tied rope" once they have left).
                string owner = PlayerController.NameForIndex(rope.ColorIndex.Value) ?? "Tied rope";
                Shadow(new Rect(panel.x + 36f, y, 160f, 32f), owner, smallBold, stateColor);
                Shadow(new Rect(panel.x + 196f, y, 90f, 32f), stateText, smallBold, stateColor);

                float t = rope.Tension.Value / breakForce;
                var bar = new Rect(panel.x + 290f, y + 7f, width - 305f, 18f);
                Bar(bar, t, TensionColor(t));
                Shadow(bar, $"{rope.Tension.Value:0} N", smallCenter, Color.white);
                y += 34f;
            }
        }

        void DrawCrosshair()
        {
            if (PlayerController.Local == null || !LocalInput.Instance.GameplayEnabled) return;
            float cx = screenW * 0.5f;
            float cy = ReferenceHeight * 0.5f;
            Box(new Rect(cx - 3f, cy - 3f, 6f, 6f), new Color(1f, 1f, 1f, 0.8f));
        }

        void DrawPrompt(Camera cam)
        {
            PlayerInteraction interaction = PlayerInteraction.Local;
            if (interaction == null) return;

            string text = interaction.GetPrompt(out Vector3 world, out bool fixedOnScreen);
            if (text != null)
            {
                // Prompts for the crane's stations sit at a fixed spot below the crosshair: in the world they landed on
                // top of the other stations' labels.
                var anchor = new Vector2(screenW * 0.5f, ReferenceHeight * 0.66f);
                if (!fixedOnScreen && cam != null && WorldToGui(cam, world, out Vector2 g) && g.x > 100f && g.x < screenW - 100f &&
                    g.y > 60f && g.y < ReferenceHeight - 60f)
                {
                    anchor = g;
                }
                Vector2 size = prompt.CalcSize(new GUIContent(text));
                var rect = new Rect(anchor.x - size.x * 0.5f - 12f, anchor.y - size.y - 8f, size.x + 24f, size.y + 10f);
                Box(rect, new Color(0f, 0f, 0f, 0.6f));
                Shadow(rect, text, prompt, Color.white);
            }

            float release = interaction.ReleaseProgress;
            if (release > 0f)
            {
                var bar = new Rect(screenW * 0.5f - 130f, ReferenceHeight * 0.72f, 260f, 20f);
                Bar(bar, release, new Color(1f, 0.6f, 0.2f));
                Shadow(bar, "Releasing...", smallCenter, Color.white);
            }

            float reset = interaction.ResetProgress;
            if (reset > 0f)
            {
                var bar = new Rect(screenW * 0.5f - 160f, ReferenceHeight * 0.76f, 320f, 20f);
                Bar(bar, reset, new Color(1f, 0.85f, 0.3f));
                Shadow(bar, "Resetting load to checkpoint...", smallCenter, Color.white);
            }
        }

        void DrawHeldRopeMeter()
        {
            PlayerController player = PlayerController.Local;
            if (player == null) return;

            Rope rope = player.HeldRope;
            RopeWinch winch = RopeWinch.FindOperatedBy(player.OwnerClientId);
            if (winch != null && winch.Point.Occupant != null) rope = winch.Point.Occupant;
            if (rope == null) return;

            RopeSystem system = RopeSystem.Instance;
            float breakForce = system != null ? system.BreakForce : 2400f;
            float t = rope.Tension.Value / breakForce;
            RopeState state = rope.State.Value;

            var bar = new Rect(screenW * 0.5f - 220f, ReferenceHeight - 80f, 440f, 24f);
            Box(new Rect(bar.x - 12f, bar.y - 40f, bar.width + 24f, bar.height + 52f), Panel);
            Bar(bar, t, TensionColor(t));
            string stateText = state == RopeState.Overloaded ? "OVERLOAD!" : state == RopeState.Taut ? "TAUT" : "slack";
            string owner = winch != null ? "Winch rope" : "Your rope";
            float fullLength = system != null ? system.RopeLength : rope.MaxLength.Value;
            Shadow(new Rect(bar.x, bar.y - 34f, bar.width, 30f),
                $"{owner}: {stateText}    {rope.Tension.Value:0} N    out {rope.MaxLength.Value:0.0} / {fullLength:0} m", smallBold, Color.white);

            if (state == RopeState.Overloaded)
            {
                if (Mathf.Repeat(Time.time * 3f, 1f) > 0.35f)
                {
                    Shadow(new Rect(bar.x, bar.y - 70f, bar.width, 30f), "ROPE OVERLOADED - ease off or it will snap!", labelBold, Bad);
                }
            }
            else if (winch == null && player.IsHandWindStalled)
            {
                Shadow(new Rect(bar.x, bar.y - 66f, bar.width, 28f), "Too heavy to haul alone - get help or use the winch", small, new Color(1f, 0.85f, 0.3f));
            }
            else if (winch == null && !player.IsBracing)
            {
                string hint = state == RopeState.Slack ? "Hold [Right Mouse] + [W] to wind in the slack"
                    : t > 0.25f ? "Hold [Right Mouse] to brace     + [W] haul in" : null;
                if (hint != null) Shadow(new Rect(bar.x, bar.y - 66f, bar.width, 28f), hint, small, Neutral);
            }
        }

        void DrawVoice()
        {
            VoiceChat voice = VoiceChat.Instance;
            PlayerController local = PlayerController.Local;
            if (voice == null || local == null) return;

            // Incoming walkie-talkie transmissions (left side, under the objective panel).
            float y = 290f;
            foreach (PlayerController player in PlayerController.All)
            {
                if (player == local || !voice.IsOnRadio(player.OwnerClientId)) continue;
                var row = new Rect(20f, y, 330f, 34f);
                Box(row, new Color(0.05f, 0.05f, 0.05f, 0.8f));
                Box(new Rect(row.x, row.y, 6f, row.height), player.PlayerColor);
                Shadow(new Rect(row.x + 16f, row.y, 240f, row.height), "RADIO  " + player.DisplayName, smallBold, player.PlayerColor);
                VoiceBars(new Rect(row.xMax - 70f, row.y + 8f, 56f, 18f), voice.GetLevel(player.OwnerClientId), player.PlayerColor);
                y += 40f;
            }

            // Your mic and walkie-talkie (bottom left).
            var panel = new Rect(20f, ReferenceHeight - 132f, 360f, 84f);
            Box(panel, Panel);
            float x = panel.x + 12f;
            float w = panel.width - 24f;

            string micText;
            Color micColor = Neutral;
            if (voice.Muted)
            {
                micText = "MIC MUTED   [M] unmute";
                micColor = Bad;
            }
            else if (!string.IsNullOrEmpty(voice.MicStatus))
            {
                micText = "MIC: " + voice.MicStatus;
                micColor = Bad;
            }
            else if (voice.LocalTalking && !voice.LocalRadio)
            {
                micText = "Talking (nearby players)";
                micColor = Good;
            }
            else
            {
                micText = voice.Mode == VoiceChat.MicMode.PushToTalk ? "Voice: hold [V] to talk" : "Voice: open mic   [M] mute";
            }
            Shadow(new Rect(x, panel.y + 6f, w - 80f, 30f), micText, smallBold, micColor);
            if (!voice.Muted && voice.HasMicrophone)
            {
                VoiceBars(new Rect(panel.xMax - 76f, panel.y + 12f, 60f, 18f), voice.LocalLevel, voice.LocalTalking ? Good : Neutral);
            }

            bool onAir = voice.LocalRadio;
            string radioText = onAir ? "ON AIR - whole team hears you" : "Walkie-talkie: hold [T]";
            Color radioColor = !onAir ? Neutral : Mathf.Repeat(Time.time * 2.5f, 1f) > 0.3f ? new Color(1f, 0.25f, 0.2f) : Color.white;
            Shadow(new Rect(x, panel.y + 44f, w, 30f), radioText, smallBold, radioColor);
        }

        /// <summary>Five rising bars lit by a 0..1 voice level.</summary>
        static void VoiceBars(Rect rect, float level, Color color)
        {
            const int count = 5;
            const float gap = 3f;
            float barWidth = (rect.width - gap * (count - 1)) / count;
            for (int i = 0; i < count; i++)
            {
                float height = rect.height * (0.35f + 0.65f * (i + 1) / count);
                bool lit = level > (i + 0.5f) / count;
                Box(new Rect(rect.x + i * (barWidth + gap), rect.yMax - height, barWidth, height), lit ? color : new Color(1f, 1f, 1f, 0.15f));
            }
        }

        void DrawToasts()
        {
            toasts.RemoveAll(m => Time.time - m.StartTime > ToastLifetime);
            float y = ReferenceHeight * 0.18f;
            foreach (ToastMessage toast in toasts)
            {
                float age = Time.time - toast.StartTime;
                float alpha = Mathf.Clamp01((ToastLifetime - age) * 2f);
                Shadow(new Rect(screenW * 0.5f - 400f, y, 800f, 32f), toast.Text, prompt, VisualUtil.WithAlpha(toast.Color, alpha));
                y += 34f;
            }
        }

        void DrawTutorial(ChallengeManager manager)
        {
            Challenge challenge = manager.Current;
            if (challenge == null || !challenge.ShowTutorialHints || tutorialStep >= TutorialText.Length) return;
            if (manager.Phase.Value != ChallengePhase.Running || PlayerController.Local == null) return;

            var rect = new Rect(screenW * 0.5f - 430f, 24f, 860f, 46f);
            Box(rect, new Color(0.1f, 0.25f, 0.45f, 0.75f));
            Shadow(rect, TutorialText[tutorialStep], prompt, Color.white);
        }

        void DrawEndScreen(ChallengeManager manager)
        {
            ChallengePhase phase = manager.Phase.Value;
            if (phase != ChallengePhase.Completed && phase != ChallengePhase.Failed) return;

            ChallengeResult r = manager.Result.Value;
            Challenge challenge = manager.Current;
            bool crane = CraneRig.Instance != null;
            TipOverLog log = manager.TipOverHistory.Value;
            int logLines = crane ? Mathf.Min(log.Count, TipOverLog.Capacity) : 0;
            float height = (crane ? 600f : 540f) + logLines * 66f + (logLines > 0 ? 34f : 0f);
            var panel = new Rect(screenW * 0.5f - 360f, Mathf.Max(10f, ReferenceHeight * 0.5f - height * 0.5f), 720f, height);
            Box(panel, new Color(0.04f, 0.04f, 0.07f, 0.9f));

            float x = panel.x + 34f;
            float w = panel.width - 68f;
            float y = panel.y + 18f;

            if (phase == ChallengePhase.Completed)
            {
                Shadow(new Rect(panel.x, y, panel.width, 60f), crane ? "JOB DONE!" : "DELIVERED!", centerBig, Good);
                y += 62f;
                Shadow(new Rect(panel.x, y, panel.width, 80f), "Grade " + (char)r.Grade, centerHuge, GradeColor((char)r.Grade));
                y += 82f;
                Shadow(new Rect(panel.x, y, panel.width, 34f), $"Score {r.Score}", prompt, Color.white);
                y += 44f;

                float par = challenge != null ? challenge.ParTime : 0f;
                Row(ref y, x, w, "Time", $"{FormatTime(r.Seconds)}  (par {FormatTime(par)})", r.TimeBonus > 0 ? "+" + r.TimeBonus : "");
                Row(ref y, x, w, "Load damage", DamageText(challenge, r), r.DamagePenalty > 0 ? "-" + r.DamagePenalty : "");
                if (crane)
                {
                    Row(ref y, x, w, "Tip-overs", $"{r.TipOvers} / {manager.MaxTipOvers}", r.TipOverPenalty > 0 ? "-" + r.TipOverPenalty : "");
                    Row(ref y, x, w, "Protected hits", r.ProtectedHits == 0 ? "none" : $"{r.ProtectedHits} (car, fence...)",
                        r.ProtectedPenalty > 0 ? "-" + r.ProtectedPenalty : "");
                }
                else
                {
                    Row(ref y, x, w, "Rope breaks", r.RopeBreaks.ToString(), r.RopeBreakPenalty > 0 ? "-" + r.RopeBreakPenalty : "");
                }
                Row(ref y, x, w, "Load resets", r.Resets.ToString(), r.ResetPenalty > 0 ? "-" + r.ResetPenalty : "");
                Row(ref y, x, w, "Teamwork", crane ? $"{r.Contributors} on the crane, {r.CoopSeconds:0}s together"
                    : $"{r.Contributors} pulled, {r.CoopSeconds:0}s together", r.TeamworkBonus > 0 ? "+" + r.TeamworkBonus : "");
            }
            else
            {
                Shadow(new Rect(panel.x, y, panel.width, 60f), r.Fail == FailReason.Fired ? "FIRED!" : "FAILED", centerBig, Bad);
                y += 70f;
                Shadow(new Rect(panel.x, y, panel.width, 34f), FailText(challenge, r), prompt, Color.white);
                y += 50f;
                Row(ref y, x, w, "Time", FormatTime(r.Seconds), "");
                if (crane && r.LiftCount > 1) Row(ref y, x, w, "Lifts delivered", $"{r.LiftsDelivered} / {r.LiftCount}", "");
                Row(ref y, x, w, "Load damage", DamageText(challenge, r), "");
                if (crane) Row(ref y, x, w, "Tip-overs", $"{r.TipOvers} / {manager.MaxTipOvers}", "");
                else Row(ref y, x, w, "Rope breaks", r.RopeBreaks.ToString(), "");
            }

            // Who was standing where when it went over (new GDD).
            if (logLines > 0)
            {
                y += 6f;
                Shadow(new Rect(x, y, w, 28f), "WHO WAS STANDING WHERE", smallBold, new Color(1f, 0.85f, 0.3f));
                y += 28f;
                for (int i = 0; i < logLines; i++)
                {
                    TipOverRecord record = log[i];
                    Shadow(new Rect(x, y, w, 24f), TipOverHeadline(challenge, record, i), smallBold, Bad);
                    y += 24f;
                    Shadow(new Rect(x + 14f, y, w - 14f, 40f), TipOverCrew(record), tinyWrap, Neutral);
                    y += 42f;
                }
            }

            float by = panel.yMax - 72f;
            NetworkManager nm = NetworkManager.Singleton;
            if (nm != null && nm.IsServer)
            {
                if (GUI.Button(new Rect(x, by, 170f, 50f), "Retry", button)) manager.HostRestart();
                if (manager.ChallengeCount > 1 && GUI.Button(new Rect(x + 190f, by, 200f, 50f), "Next challenge", button)) manager.HostNext();
                Shadow(new Rect(x + 410f, by, 150f, 50f), "Esc: menu", small, Neutral);
            }
            else
            {
                Shadow(new Rect(panel.x, by, panel.width, 50f), "Waiting for the host to continue...", prompt, Neutral);
            }
        }

        static string FailText(Challenge challenge, ChallengeResult r)
        {
            switch (r.Fail)
            {
                case FailReason.TimeUp: return "Time ran out.";
                case FailReason.Fired: return "Too many tip-overs. The crew is fired!";
                case FailReason.LoadDestroyed:
                {
                    Load broken = null;
                    if (challenge != null)
                    {
                        for (int i = 0; i < challenge.LiftCount; i++)
                        {
                            Load l = challenge.GetLoad(i);
                            if (l != null && l.IsBroken) broken = l;
                        }
                    }
                    if (broken == null) return "The load was destroyed.";
                    return broken.IsFragile ? $"The {broken.DisplayName.ToLowerInvariant()} shattered." : $"The {broken.DisplayName.ToLowerInvariant()} was destroyed.";
                }
                default: return "";
            }
        }

        /// <summary>"23%", or per load for a job with lifts ("crate 12%, glass cabinet 30%").</summary>
        static string DamageText(Challenge challenge, ChallengeResult r)
        {
            if (challenge == null || !challenge.HasLifts) return $"{r.DamagePercent * 100f:0}%";
            var text = new System.Text.StringBuilder();
            for (int i = 0; i < challenge.LiftCount; i++)
            {
                Load l = challenge.GetLoad(i);
                if (l == null) continue;
                if (text.Length > 0) text.Append(",  ");
                text.Append(l.DisplayName.ToLowerInvariant()).Append(' ').Append((l.DamagePercent * 100f).ToString("0")).Append('%');
            }
            return text.Length > 0 ? text.ToString() : $"{r.DamagePercent * 100f:0}%";
        }

        static string TipOverHeadline(Challenge challenge, TipOverRecord record, int index)
        {
            string side = record.Side > 0 ? "front heavy" : "back heavy";
            string load = record.LoadOnHook
                ? $", {(challenge != null ? challenge.GetLiftName(record.Lift) : "the load")} on the hook"
                : ", nothing on the hook";
            return $"#{index + 1}  {FormatTime(record.Seconds)}  {side.ToUpperInvariant()}{load}";
        }

        static string TipOverCrew(TipOverRecord record)
        {
            string counterweight;
            if (record.Counterweight < 0) counterweight = "nobody";
            else
            {
                counterweight = $"{Who(record.Counterweight)} {record.CounterweightDistance:0.0} m back";
                if (record.Crouched) counterweight += " crouched";
                if (record.Hopping) counterweight += " mid-hop";
            }
            string hook = record.Hook < 0 ? "nobody" : $"{Who(record.Hook)} {record.HookHeight:0.0} m up";
            return $"Counterweight: {counterweight}.   Pivot: {PartWho(record, RigPart.Pivot)}.   Hook: {hook}.   " +
                   $"Winch: {PartWho(record, RigPart.Winch)}.";
        }

        static string PartWho(TipOverRecord record, RigPart part)
        {
            sbyte who = record.Get(part);
            if (who < 0) return "nobody";
            return record.IsMerged(part) ? "(" + Who(who) + ")" : Who(who);
        }

        static string Who(sbyte playerIndex) => PlayerController.NameForIndex(playerIndex) ?? "P" + (playerIndex + 1);

        void Row(ref float y, float x, float w, string name, string value, string points)
        {
            Shadow(new Rect(x, y, 200f, 30f), name, label, Neutral);
            Shadow(new Rect(x + 200f, y, w - 290f, 30f), value, value.Length > 30 ? small : label, Color.white);
            if (!string.IsNullOrEmpty(points)) Shadow(new Rect(x + w - 90f, y, 90f, 30f), points, labelBold, points[0] == '-' ? Bad : Good);
            y += 32f;
        }

        void DrawHelp()
        {
            string[] lines = CraneRig.Instance != null ? RigHUD.HelpLines : new[]
            {
                "CONTROLS  (keyboard & mouse / gamepad)",
                "",
                "WASD / Left stick ................ Move (walk)",
                "Hold Left Shift / click L-stick .. Run",
                "Mouse / Right stick, Wheel ...... Camera, zoom",
                "E / X ............................... Attach rope, tie off, take a rope end,",
                "                                         route over a pulley, operate a winch",
                "Hold R / B ......................... Release (drop / remove) a rope",
                "Hold Right Mouse / LT ............ Brace: hold position, resist the pull",
                "  + W / S  (+ Left stick) ......... While bracing: wind your rope in / pay it out (hand over hand)",
                "Space / A .......................... Jump (also leaves a winch)",
                "Q or Middle Mouse / RB .......... Ping a spot for your team",
                "Hold Backspace / Select ......... Reset the load to its checkpoint (+time)",
                "Hold T / LB ........................ Walkie-talkie: the whole team hears you",
                "Hold V / D-pad down ............. Push-to-talk (if chosen in the Esc menu)",
                "M / D-pad up ...................... Mute / unmute your microphone",
                "Esc / Start ........................ Menu, mouse cursor, voice settings",
                "F1 .................................... Toggle this help",
                "",
                "HOW TO LIFT: attach a rope, then walk AWAY (backward) to haul it. Brace to hold.",
                "Brace and press W to wind in slack, or to haul a load up hand over hand (~900 N).",
                "Route a rope over a pulley to turn a sideways pull into a lift.",
                "Tie ropes to anchors to hold a load while you re-rig.",
                "Overloaded ropes flash red, then SNAP. Heavy loads need teammates!",
                "Nearby players hear your voice. Use the walkie-talkie for anyone far away.",
            };

            float panelHeight = lines.Length * 30f + 40f;
            var panel = new Rect(screenW * 0.5f - 380f, ReferenceHeight * 0.5f - panelHeight * 0.5f, 760f, panelHeight);
            Box(panel, new Color(0f, 0f, 0f, 0.85f));
            float y = panel.y + 20f;
            foreach (string line in lines)
            {
                GUI.Label(new Rect(panel.x + 30f, y, panel.width - 60f, 30f), line, line.StartsWith("CONTROLS") ? labelBold : label);
                y += 30f;
            }
        }

        // ================================================================== helpers

        void EdgeMarker(Camera cam, Vector3 world, string text, Color color, float size)
        {
            Vector3 sp = cam.WorldToScreenPoint(world);
            bool behind = sp.z < 0f;
            var g = new Vector2(sp.x / scale, (Screen.height - sp.y) / scale);
            if (behind) g = new Vector2(screenW - g.x, ReferenceHeight - g.y); // mirror points behind the camera

            const float margin = 60f;
            bool onScreen = !behind && g.x > margin && g.x < screenW - margin && g.y > margin && g.y < ReferenceHeight - margin;
            if (!onScreen)
            {
                var center = new Vector2(screenW * 0.5f, ReferenceHeight * 0.5f);
                Vector2 d = g - center;
                if (d.sqrMagnitude < 1f) d = Vector2.up;
                float sx = (screenW * 0.5f - margin) / Mathf.Max(0.001f, Mathf.Abs(d.x));
                float sy = (ReferenceHeight * 0.5f - margin) / Mathf.Max(0.001f, Mathf.Abs(d.y));
                g = center + d * Mathf.Min(sx, sy);
                string arrow = Mathf.Abs(d.x) > Mathf.Abs(d.y) ? (d.x > 0f ? ">> " : "<< ") : (d.y > 0f ? "vv " : "^^ ");
                text = arrow + text;
            }

            Box(new Rect(g.x - size * 0.5f, g.y - size * 0.5f, size, size), color);
            Shadow(new Rect(g.x - 130f, g.y + size * 0.5f + 2f, 260f, 28f), text, smallCenter, color);
        }

        bool WorldToGui(Camera cam, Vector3 world, out Vector2 gui)
        {
            Vector3 sp = cam.WorldToScreenPoint(world);
            gui = new Vector2(sp.x / scale, (Screen.height - sp.y) / scale);
            return sp.z > 0f;
        }

        static Color TensionColor(float t)
        {
            if (t < 0.5f) return Color.Lerp(Good, new Color(1f, 0.9f, 0.2f), t / 0.5f);
            if (t < 0.8f) return Color.Lerp(new Color(1f, 0.9f, 0.2f), new Color(1f, 0.5f, 0.1f), (t - 0.5f) / 0.3f);
            return Bad;
        }

        static Color GradeColor(char grade)
        {
            switch (grade)
            {
                case 'S': return new Color(1f, 0.85f, 0.2f);
                case 'A': return Good;
                case 'B': return new Color(0.5f, 0.8f, 1f);
                case 'C': return Neutral;
                default: return Bad;
            }
        }

        static string FormatTime(float seconds)
        {
            seconds = Mathf.Max(0f, seconds);
            return $"{(int)(seconds / 60f):00}:{(int)(seconds % 60f):00}";
        }

        static void Box(Rect rect, Color color)
        {
            Color old = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = old;
        }

        static void Bar(Rect rect, float t, Color fill)
        {
            Box(rect, BarBack);
            Box(new Rect(rect.x, rect.y, rect.width * Mathf.Clamp01(t), rect.height), fill);
        }

        static void Shadow(Rect rect, string text, GUIStyle style, Color color)
        {
            Color old = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.8f * color.a);
            GUI.Label(new Rect(rect.x + 2f, rect.y + 2f, rect.width, rect.height), text, style);
            GUI.color = color;
            GUI.Label(rect, text, style);
            GUI.color = old;
        }

        void EnsureStyles()
        {
            if (label != null) return;
            label = new GUIStyle(GUI.skin.label) { fontSize = 20, richText = false, wordWrap = false, alignment = TextAnchor.MiddleLeft };
            label.normal.textColor = Color.white;
            labelBold = new GUIStyle(label) { fontStyle = FontStyle.Bold };
            small = new GUIStyle(label) { fontSize = 17 };
            smallBold = new GUIStyle(small) { fontStyle = FontStyle.Bold };
            smallCenter = new GUIStyle(small) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
            title = new GUIStyle(labelBold) { fontSize = 26 };
            wrap = new GUIStyle(label) { fontSize = 18, wordWrap = true, alignment = TextAnchor.UpperLeft };
            centerBig = new GUIStyle(labelBold) { fontSize = 46, alignment = TextAnchor.MiddleCenter };
            centerHuge = new GUIStyle(labelBold) { fontSize = 64, alignment = TextAnchor.MiddleCenter };
            prompt = new GUIStyle(labelBold) { fontSize = 22, alignment = TextAnchor.MiddleCenter };
            button = new GUIStyle(GUI.skin.button) { fontSize = 22, fontStyle = FontStyle.Bold };
            tinyWrap = new GUIStyle(label) { fontSize = 15, wordWrap = true, alignment = TextAnchor.UpperLeft };
        }
    }
}
