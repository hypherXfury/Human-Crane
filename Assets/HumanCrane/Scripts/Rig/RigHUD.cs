using Unity.Netcode;
using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// Crane rig HUD (IMGUI, every peer): the balance gauge (top middle) with the red countdown and, right under it, the
    /// Tip-Over meter (hard hats: tip-overs left); the crew (who plays which part, what is merged); your part's controls
    /// card (shown for a few seconds when you take a part, then folded to one line; F1 brings it back); the rope length;
    /// labels on the stations (never under the prompt, never on top of each other); a warning while nobody is the
    /// Counterweight; the "TIP-OVER 1/3" stamp and the crane-down banner; the spotter view's readout; F2 debug numbers.
    /// Added automatically by <see cref="CraneRig"/>.
    /// </summary>
    [RequireComponent(typeof(CraneRig))]
    public class RigHUD : MonoBehaviour
    {
        const float ReferenceHeight = 1080f;

        static readonly Color Good = new Color(0.45f, 1f, 0.5f);
        static readonly Color Warn = new Color(1f, 0.85f, 0.2f);
        static readonly Color Bad = new Color(1f, 0.35f, 0.25f);
        static readonly Color Neutral = new Color(0.9f, 0.9f, 0.9f);
        static readonly Color Panel = new Color(0f, 0f, 0f, 0.5f);

        public static readonly string[] HelpLines =
        {
            "THE HUMAN CRANE  (keyboard & mouse / gamepad)",
            "",
            "Walk to a part, press E / X to take it. Hold R / B to get off.",
            "",
            "COUNTERWEIGHT (pegs at the back of the post): you balance the beam",
            "   W / S  walk to the pivot / to the back end   (Shift: run)",
            "   C or Ctrl / R3  crouch: heavier    Space / A  hop: lighter",
            "PIVOT (hug the post): turn the crane",
            "   A / D  turn    Hold Right Mouse / LT  brace (lock it)",
            "WINCH (the drum on the post): raise / lower the hook   Tab / Y  spotter view",
            "   W / S, mouse wheel, RT / LT",
            "HOOK (the hook block on the rope): hang on and carry the load",
            "   WASD  walk / swing    Space  push off a wall",
            "   E  grab / let go of the load    Tab / Y  wide view (spotter)",
            "F / D-pad right  swap parts with the crew (between lifts)",
            "",
            "2 players: the Counterweight also turns (A/D, Right Mouse),",
            "the Hook also runs the winch (wheel / triggers) and has the spotter view.",
            "SOLO: climb on as the Counterweight. You also turn and winch (wheel),",
            "and press E to hook the load when the hook block is on its orange ring.",
            "Nobody on the back end = a load tips the crane. Leaning back lifts the tip.",
            "Red for 1.5 s and the crane goes over. 3 tip-overs and you're FIRED.",
            "Don't hit the client's car or the fence. The glass cabinet is FRAGILE.",
            "Hold Backspace: reset the load.  F2: rig numbers.  Esc: menu.",
        };

        /// <summary>Seconds a part's full controls card stays up after you take the part (or press F1).</summary>
        const float CardSeconds = 10f;

        static readonly Color HatYellow = new Color(1f, 0.82f, 0.1f);
        static Texture2D hatTexture;
        static int stampNumber;
        static float stampStart = -100f;

        CraneRig rig;
        bool showDebug;
        float scale = 1f;
        float screenW = 1920f;
        GUIStyle label, labelBold, small, smallBold, smallCenter, title, stamp, banner;
        string cardKey;
        float cardUntil;
        readonly System.Collections.Generic.List<Rect> placedLabels = new System.Collections.Generic.List<Rect>(4);
        readonly System.Collections.Generic.List<string> cardLines = new System.Collections.Generic.List<string>(8);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            stampNumber = 0;
            stampStart = -100f;
        }

        /// <summary>Every peer, from the tip-over feedback: the big "TIP-OVER n/3" stamp.</summary>
        public static void ShowTipOverStamp(int number)
        {
            stampNumber = number;
            stampStart = Time.time;
        }

        void Awake()
        {
            rig = GetComponent<CraneRig>();
        }

        void Update()
        {
            if (UnityEngine.InputSystem.Keyboard.current != null && UnityEngine.InputSystem.Keyboard.current.f2Key.wasPressedThisFrame)
            {
                showDebug = !showDebug;
            }
            if (LocalInput.Instance.HelpPressed) cardUntil = Time.time + CardSeconds; // F1: your part's card again
        }

        // ================================================================== notices

        public static string PartName(RigPart part)
        {
            switch (part)
            {
                case RigPart.Counterweight: return "COUNTERWEIGHT";
                case RigPart.Pivot: return "PIVOT";
                case RigPart.Hook: return "HOOK";
                case RigPart.Winch: return "WINCH";
                default: return "";
            }
        }

        public static void ShowNotice(RigNotice notice, RigPart part)
        {
            switch (notice)
            {
                case RigNotice.Mounted:
                    GameHUD.Toast($"You are the {PartName(part)}", Good);
                    FeedbackFX.PlayConfirm();
                    break;
                case RigNotice.Dismounted: GameHUD.Toast($"Off the {PartName(part)}", Neutral); break;
                case RigNotice.Occupied: GameHUD.Toast($"Someone is already the {PartName(part)}", Bad); FeedbackFX.PlayError(); break;
                case RigNotice.TooFar: GameHUD.Toast("Too far away", Bad); FeedbackFX.PlayError(); break;
                case RigNotice.HookOutOfReach: GameHUD.Toast("The hook is out of reach: lower it with the winch", Bad); FeedbackFX.PlayError(); break;
                case RigNotice.LoadGrabbed: GameHUD.Toast("Load on the hook!", Good); break;
                case RigNotice.LoadReleased: GameHUD.Toast("Load let go", Neutral); break;
                case RigNotice.NothingInReach: GameHUD.Toast("No load in reach: get your hands to its orange ring", Bad); FeedbackFX.PlayError(); break;
                case RigNotice.RigDown: GameHUD.Toast("Hold on: the crane is down! It resets in a moment.", Bad); FeedbackFX.PlayError(); break;
                case RigNotice.Swapped:
                    GameHUD.Toast($"Parts swapped: you are the {PartName(part)} now", Good);
                    FeedbackFX.PlayConfirm();
                    break;
                case RigNotice.SwapNotNow: GameHUD.Toast("Swap parts between lifts: let go of the load first", Bad); FeedbackFX.PlayError(); break;
                case RigNotice.Reseated: GameHUD.Toast($"Back on the crane as the {PartName(part)}", Good); break;
                case RigNotice.HookBlockNotOnLoad:
                    GameHUD.Toast("Lower the hook block onto the load's orange ring first (Tab: spotter view)", Bad);
                    FeedbackFX.PlayError();
                    break;
            }
        }

        // ================================================================== Tip-Over meter (hard hats)

        /// <summary>
        /// The Tip-Over meter as hard hats (new GDD: "the three hard-hat icons top-left show the tip-overs left"):
        /// yellow = left, grey with a red cross = used. Returns the width drawn.
        /// </summary>
        public static float DrawHardHats(Vector2 position, float height, int used, int max, float pulse = 0f)
        {
            Texture2D hat = HatTexture;
            float width = height * hat.width / hat.height;
            float x = position.x;
            Color old = GUI.color;
            for (int i = 0; i < max; i++)
            {
                var rect = new Rect(x, position.y, width, height);
                bool lost = i >= max - used;
                if (pulse > 0f && i == max - used)
                {
                    // The hat just lost: pops up big and settles.
                    float grow = 1f + 0.6f * pulse * Mathf.Abs(Mathf.Sin(pulse * 14f));
                    rect = new Rect(rect.center.x - width * grow * 0.5f, rect.center.y - height * grow * 0.5f, width * grow, height * grow);
                }
                GUI.color = new Color(0f, 0f, 0f, 0.6f);
                GUI.DrawTexture(new Rect(rect.x + 2f, rect.y + 2f, rect.width, rect.height), hat);
                GUI.color = lost ? new Color(0.35f, 0.35f, 0.35f, 0.9f) : HatYellow;
                GUI.DrawTexture(rect, hat);
                if (lost)
                {
                    GUI.color = new Color(1f, 0.2f, 0.15f, 0.95f);
                    Matrix4x4 matrix = GUI.matrix;
                    Vector2 c = rect.center;
                    for (int k = -1; k <= 1; k += 2)
                    {
                        GUI.matrix = matrix * Matrix4x4.TRS(c, Quaternion.Euler(0f, 0f, 45f * k), Vector3.one) * Matrix4x4.TRS(-c, Quaternion.identity, Vector3.one);
                        GUI.DrawTexture(new Rect(c.x - width * 0.45f, c.y - 2.5f, width * 0.9f, 5f), Texture2D.whiteTexture);
                    }
                    GUI.matrix = matrix;
                }
                x += width + 6f;
            }
            GUI.color = old;
            return x - position.x;
        }

        /// <summary>A white hard-hat silhouette (dome, ridge and brim), tinted when drawn.</summary>
        static Texture2D HatTexture
        {
            get
            {
                if (hatTexture != null) return hatTexture;
                const int w = 64, h = 44;
                hatTexture = new Texture2D(w, h, TextureFormat.RGBA32, false)
                {
                    name = "Hard Hat (runtime)",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                    hideFlags = HideFlags.DontSave,
                };
                var pixels = new Color32[w * h];
                for (int y = 0; y < h; y++)
                {
                    for (int x = 0; x < w; x++)
                    {
                        // y = 0 is the bottom row. Brim: a flat band near the bottom. Dome: a half ellipse above it.
                        float px = x + 0.5f, py = y + 0.5f;
                        float brim = Mathf.Clamp01(Mathf.Min(Mathf.Min(py - 3f, 10f - py), 31.5f - Mathf.Abs(px - 32f)) + 0.5f);
                        float dx = (px - 32f) / 23f, dy = (py - 9f) / 31f;
                        float dome = py >= 9f ? Mathf.Clamp01((1f - Mathf.Sqrt(dx * dx + dy * dy)) * 22f) : 0f;
                        float alpha = Mathf.Max(brim, dome);
                        // A darker ridge down the middle of the dome, and a darker band where the dome meets the brim.
                        float shade = dome > 0f && Mathf.Abs(px - 32f) < 3f ? 0.78f : 1f;
                        if (py >= 9f && py < 12.5f && Mathf.Abs(px - 32f) < 23f) shade = Mathf.Min(shade, 0.85f);
                        byte v = (byte)(255f * shade);
                        pixels[y * w + x] = new Color32(v, v, v, (byte)(255f * alpha));
                    }
                }
                hatTexture.SetPixels32(pixels);
                hatTexture.Apply(false, true);
                return hatTexture;
            }
        }

        // ================================================================== drawing

        void OnGUI()
        {
            NetworkManager nm = NetworkManager.Singleton;
            if (nm == null || !(nm.IsServer || nm.IsConnectedClient) || rig == null || !rig.IsSpawned) return;

            EnsureStyles();
            scale = Screen.height / ReferenceHeight;
            screenW = Screen.width / scale;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));

            PlayerController local = PlayerController.Local;
            Camera cam = Camera.main;
            if (cam != null) DrawWorldLabels(cam, local);
            DrawGauge();
            DrawCrew(local);
            if (local != null) DrawPart(local);
            DrawSpotter(cam);
            DrawTipOver();
            if (showDebug) DrawDebug();

            GUI.matrix = Matrix4x4.identity;
        }

        /// <summary>The crane-down banner (with the reset countdown) and the "TIP-OVER n/3" stamp.</summary>
        void DrawTipOver()
        {
            ChallengeManager manager = ChallengeManager.Instance;
            int max = manager != null && manager.IsSpawned ? manager.MaxTipOvers : 3;
            bool fired = manager != null && manager.CrewBeingFired;

            if (rig.IsTipping)
            {
                float left = rig.TipResetTime - (Time.time - rig.TipStartedAt);
                string text = fired ? "THE CRANE WENT OVER... AGAIN." : $"THE CRANE WENT OVER!   Back on in {Mathf.Max(1, Mathf.CeilToInt(left))}";
                var rect = new Rect(screenW * 0.5f - 420f, ReferenceHeight * 0.28f, 840f, 54f);
                Box(rect, new Color(0.35f, 0.05f, 0.03f, 0.8f));
                Shadow(rect, text, banner, Color.white);
            }

            float age = Time.time - stampStart;
            if (age < 0f || age > 3.2f) return;
            // Slams in big, settles, fades out.
            float punch = age < 0.14f ? Mathf.Lerp(2.4f, 1f, age / 0.14f) : 1f + 0.04f * Mathf.Exp(-(age - 0.14f) * 9f) * Mathf.Sin((age - 0.14f) * 40f);
            float alpha = Mathf.Clamp01((3.2f - age) * 2.5f);
            var center = new Vector2(screenW * 0.5f, ReferenceHeight * 0.45f);
            Matrix4x4 matrix = GUI.matrix;
            GUI.matrix = matrix * Matrix4x4.TRS(center, Quaternion.Euler(0f, 0f, -9f), new Vector3(punch, punch, 1f))
                         * Matrix4x4.TRS(-center, Quaternion.identity, Vector3.one);

            bool firedNow = stampNumber >= max;
            var box = new Rect(center.x - 330f, center.y - 78f, 660f, firedNow ? 170f : 130f);
            Color red = new Color(0.92f, 0.12f, 0.08f, alpha);
            // Rubber-stamp look: a thick red frame.
            Box(new Rect(box.x, box.y, box.width, 10f), red);
            Box(new Rect(box.x, box.yMax - 10f, box.width, 10f), red);
            Box(new Rect(box.x, box.y, 10f, box.height), red);
            Box(new Rect(box.xMax - 10f, box.y, 10f, box.height), red);
            Box(new Rect(box.x + 10f, box.y + 10f, box.width - 20f, box.height - 20f), new Color(1f, 0.95f, 0.88f, 0.75f * alpha));
            string text2 = stampNumber > 0 ? $"TIP-OVER {stampNumber}/{max}" : "TIP-OVER!";
            Shadow(new Rect(box.x, box.y + 14f, box.width, 100f), text2, stamp, red);
            if (firedNow) Shadow(new Rect(box.x, box.y + 104f, box.width, 52f), "YOU'RE FIRED!", banner, red);
            GUI.matrix = matrix;
        }

        /// <summary>Spotter view: what it is, and how high the load is above where it would land.</summary>
        void DrawSpotter(Camera cam)
        {
            ThirdPersonCamera view = ThirdPersonCamera.Instance;
            if (view == null || !view.InSpotterView) return;
            var rect = new Rect(screenW * 0.5f - 300f, 196f, 600f, 34f);
            Box(rect, Panel);
            Shadow(rect, "SPOTTER VIEW: call the drop!   (Tab: next view)", smallCenter, Warn);

            RigVisuals visuals = rig.GetComponent<RigVisuals>();
            if (visuals == null || !visuals.HasDropMarker || cam == null) return;
            if (!WorldToGui(cam, visuals.DropTop + Vector3.up * 0.3f, out Vector2 g)) return;
            string text = $"{visuals.DropHeight:0.0} m to go" + (visuals.DropInZone ? "  (over the zone)" : "  (NOT over the zone)");
            Shadow(new Rect(g.x - 200f, g.y - 40f, 400f, 30f), text, smallCenter, visuals.DropInZone ? Good : Bad);
        }

        /// <summary>
        /// Top middle: the balance gauge, what to do about it, the Tip-Over meter (hard hats left), the red countdown,
        /// and a warning while nobody stands on the back end.
        /// </summary>
        void DrawGauge()
        {
            float value = rig.Gauge.Value;
            float abs = Mathf.Abs(value);
            const float width = 560f;
            var bar = new Rect(screenW * 0.5f - width * 0.5f, 34f, width, 26f);
            ChallengeManager manager = ChallengeManager.Instance;
            bool job = manager != null && manager.IsSpawned;
            Box(new Rect(bar.x - 14f, 8f, bar.width + 28f, job ? 128f : 84f), Panel);

            // Zones: red | yellow | green | yellow | red (front heavy = right).
            Zone(bar, -1f, -0.8f, Bad);
            Zone(bar, -0.8f, -0.5f, Warn);
            Zone(bar, -0.5f, 0.5f, Good);
            Zone(bar, 0.5f, 0.8f, Warn);
            Zone(bar, 0.8f, 1f, Bad);

            float clamped = Mathf.Clamp(value, -1f, 1f);
            float x = bar.x + (clamped + 1f) * 0.5f * bar.width;
            bool red = abs > CraneRig.RedZone;
            bool blink = red && Mathf.Repeat(Time.time * 4f, 1f) > 0.5f;
            Box(new Rect(x - 4f, bar.y - 6f, 8f, bar.height + 12f), blink ? Bad : Color.white);

            Shadow(new Rect(bar.x, 10f, 200f, 24f), "<< BACK HEAVY", small, Neutral);
            Shadow(new Rect(bar.xMax - 200f, 10f, 200f, 24f), "FRONT HEAVY >>", small, Neutral);
            string state = rig.IsTipping ? "OVER IT GOES!"
                : red ? (value > 0f ? "TOO FRONT HEAVY!  Counterweight: walk BACK" : "TOO BACK HEAVY!  Counterweight: walk IN")
                : abs > 0.5f ? (value > 0f ? "Front heavy... careful" : "Back heavy... careful")
                : abs > 0.2f ? (value > 0f ? "leaning front" : "leaning back")
                : "BALANCED";
            Shadow(new Rect(bar.x, bar.yMax + 2f, bar.width, 26f), state, smallCenter, red ? Bad : abs > 0.5f ? Warn : Good);

            float y = bar.yMax + 32f;
            if (job)
            {
                // The Tip-Over meter (new GDD "Shared failure"): one hard hat per tip-over left.
                int max = manager.MaxTipOvers;
                int used = Mathf.Clamp(manager.TipOvers.Value, 0, max);
                float age = Time.time - stampStart;
                float pulse = stampNumber > 0 && age >= 0f && age < 2.5f ? 1f - age / 2.5f : 0f;
                const float hatHeight = 32f;
                float hatsWidth = max * (hatHeight * 64f / 44f + 6f);
                float left = screenW * 0.5f - (190f + hatsWidth) * 0.5f;
                Shadow(new Rect(left, y, 184f, hatHeight), "TIP-OVERS LEFT", labelBold, used >= max - 1 && max > 1 ? Bad : Neutral);
                DrawHardHats(new Vector2(left + 190f, y), hatHeight, used, max, pulse);
                y += hatHeight + 8f;
            }

            // Red countdown: it goes over when this fills up.
            float redTime = rig.RedTime.Value;
            if (redTime > 0.05f && !rig.IsTipping)
            {
                float t = Mathf.Clamp01(redTime / Mathf.Max(0.1f, rig.RedTimeToTip));
                var fill = new Rect(bar.x, y + 4f, bar.width, 16f);
                Box(fill, new Color(0.15f, 0.15f, 0.15f, 0.9f));
                bool blinkFill = Mathf.Repeat(Time.time * 8f, 1f) > 0.5f;
                Box(new Rect(fill.x, fill.y, fill.width * t, fill.height), blinkFill ? Bad : new Color(1f, 0.6f, 0.2f));
                Shadow(fill, "TIPPING!", smallCenter, Color.white);
                y += 24f;
            }

            // Nobody on the back end: say so (there is no robot arm; a load will tip it).
            if (!rig.HasCounterweight && rig.AnySeatTaken && !rig.IsTipping)
            {
                bool on = Mathf.Repeat(Time.time * 1.5f, 1f) > 0.25f;
                var warn = new Rect(screenW * 0.5f - 330f, y + 4f, 660f, 28f);
                Box(warn, new Color(0.35f, 0.05f, 0.03f, 0.75f));
                Shadow(warn, "Nobody on the COUNTERWEIGHT: a load will tip the crane!", smallCenter, on ? Bad : Color.white);
            }
        }

        static void Zone(Rect bar, float from, float to, Color color)
        {
            float x0 = bar.x + (from + 1f) * 0.5f * bar.width;
            float x1 = bar.x + (to + 1f) * 0.5f * bar.width;
            Box(new Rect(x0, bar.y, x1 - x0, bar.height), new Color(color.r, color.g, color.b, 0.75f));
        }

        void DrawCrew(PlayerController local)
        {
            const float width = 380f;
            var panel = new Rect(screenW - width - 20f, 20f, width, 176f);
            Box(panel, Panel);
            Shadow(new Rect(panel.x + 14f, panel.y + 6f, width - 28f, 30f), "CREW", labelBold, Warn);
            float y = panel.y + 40f;
            for (RigPart part = RigPart.Counterweight; part <= RigPart.Winch; part++)
            {
                CrewRow(part, ref y, panel, local);
            }
        }

        void CrewRow(RigPart part, ref float y, Rect panel, PlayerController local)
        {
            string text;
            Color color = Neutral;
            ulong rider = rig.RiderOf(part);
            PlayerController player = PlayerController.FindByClientId(rider);
            if (player != null)
            {
                text = player.DisplayName + (player == local ? "  (you)" : "");
                color = player.PlayerColor;
            }
            else
            {
                PlayerController merged = PlayerController.FindByClientId(rig.ControllerIdOf(part));
                PlayerController blockUser = PlayerController.FindByClientId(rig.ControllerIdOf(RigPart.Winch));
                if (merged != null)
                {
                    text = "with " + merged.DisplayName + (merged == local ? " (you)" : "");
                    color = Color.Lerp(merged.PlayerColor, Neutral, 0.5f);
                }
                else if (part == RigPart.Counterweight)
                {
                    text = "nobody: a load tips it!";
                    color = rig.AnySeatTaken ? Bad : Neutral;
                }
                else if (part == RigPart.Hook && blockUser != null)
                {
                    text = "hook block (" + blockUser.DisplayName + (blockUser == local ? ", you" : "") + ": E)";
                    color = Color.Lerp(blockUser.PlayerColor, Neutral, 0.5f);
                }
                else
                {
                    text = part == RigPart.Pivot ? "free (holds still)" : "free";
                }
            }
            Shadow(new Rect(panel.x + 14f, y, 160f, 30f), PartName(part), smallBold, Neutral);
            Shadow(new Rect(panel.x + 170f, y, panel.width - 184f, 30f), text, smallBold, color);
            y += 32f;
        }

        /// <summary>
        /// Your part's controls card: in full for <see cref="CardSeconds"/> after you take a part (or swap, or press F1),
        /// then folded to one line with the rope length, so the screen isn't full of small text.
        /// </summary>
        void DrawPart(PlayerController local)
        {
            RigPart part = rig.SeatOf(local.OwnerClientId);
            if (part == RigPart.None)
            {
                cardKey = null;
                return;
            }
            bool turns = rig.Controls(local.OwnerClientId, RigPart.Pivot);
            bool winches = rig.Controls(local.OwnerClientId, RigPart.Winch);
            bool hooksWithBlock = winches && rig.HookBlockInUse;

            string heading = PartName(part);
            if (turns && part != RigPart.Pivot) heading += " + PIVOT";
            if (winches && part != RigPart.Winch) heading += " + WINCH";

            string key = heading + (hooksWithBlock ? " block" : "");
            if (key != cardKey)
            {
                cardKey = key;
                cardUntil = Time.time + CardSeconds;
            }

            bool showsRope = winches || part == RigPart.Hook;
            string rope = rig.WinchStalled.Value ? "TOO HEAVY for the winch!"
                : $"Rope {rig.RopeLength.Value:0.0} m (of {rig.MaxRopeLength:0})";
            Color ropeColor = rig.WinchStalled.Value ? Bad : Neutral;
            const float width = 500f;

            if (Time.time > cardUntil)
            {
                // Folded: who you are, the rope, and how to see the controls again.
                var folded = new Rect(screenW - width - 20f, ReferenceHeight - 96f - 150f, width, 86f);
                Box(folded, Panel);
                Shadow(new Rect(folded.x + 14f, folded.y + 6f, width - 28f, 34f), "You: " + heading, title, local.PlayerColor);
                string line = (showsRope ? rope + "     " : "") + "F1: controls";
                Shadow(new Rect(folded.x + 14f, folded.y + 46f, width - 28f, 28f), line, smallBold, ropeColor);
                return;
            }

            cardLines.Clear();
            switch (part)
            {
                case RigPart.Counterweight:
                    cardLines.Add("W / S  walk the beam (Shift: run)");
                    cardLines.Add("C / Ctrl  crouch: heavier     Space  hop: lighter");
                    break;
                case RigPart.Pivot:
                    cardLines.Add("A / D  turn the crane     Hold Right Mouse  brace");
                    break;
                case RigPart.Winch:
                    cardLines.Add("W / S or Wheel  raise / lower the hook");
                    break;
                case RigPart.Hook:
                    cardLines.Add("WASD  swing (walk while the rope is slack)");
                    cardLines.Add("Space  push off a wall     E  grab / let go of the load");
                    break;
            }
            if (turns && part != RigPart.Pivot) cardLines.Add("A / D  turn the crane     Right Mouse  brace");
            if (winches && part != RigPart.Winch) cardLines.Add("Wheel / RT-LT  raise / lower the hook");
            if (hooksWithBlock) cardLines.Add("E  hook / unhook: hook block on the orange ring");
            if (part == RigPart.Hook) cardLines.Add("Tab  views: hook / wide" + (winches ? " / spotter" : ""));
            else if (winches) cardLines.Add("Tab  spotter view of the drop zone");
            cardLines.Add("F  swap parts     Hold R  get off");

            float height = 52f + cardLines.Count * 28f + (showsRope ? 30f : 0f);
            var panel = new Rect(screenW - width - 20f, ReferenceHeight - height - 150f, width, height);
            Box(panel, Panel);
            Shadow(new Rect(panel.x + 14f, panel.y + 6f, width - 28f, 34f), "You: " + heading, title, local.PlayerColor);
            float y = panel.y + 44f;
            foreach (string line in cardLines)
            {
                Shadow(new Rect(panel.x + 14f, y, width - 28f, 28f), line, small, Color.white);
                y += 28f;
            }
            if (showsRope) Shadow(new Rect(panel.x + 14f, y + 2f, width - 28f, 28f), rope, smallBold, ropeColor);
        }

        /// <summary>
        /// Station names near the rig (off the rig only). The one you aim at is left out (the prompt names it), and labels
        /// that would land on top of each other are stacked instead.
        /// </summary>
        void DrawWorldLabels(Camera cam, PlayerController local)
        {
            bool onRig = local != null && rig.SeatOf(local.OwnerClientId) != RigPart.None;
            if (onRig || local == null) return;
            PlayerInteraction interaction = PlayerInteraction.Local;
            RigPart aimed = interaction != null ? interaction.RigTarget : RigPart.None;
            placedLabels.Clear();
            for (RigPart part = RigPart.Counterweight; part <= RigPart.Winch; part++)
            {
                if (part == aimed) continue;
                if (part == RigPart.Hook && rig.HookRider.Value != CraneRig.Nobody) continue;
                Vector3 station = rig.StationPoint(part);
                float distance = Vector3.Distance(local.transform.position, station);
                if (distance > 18f) continue;
                if (!WorldToGui(cam, station + Vector3.up * 0.6f, out Vector2 g)) continue;
                bool taken = rig.RiderOf(part) != CraneRig.Nobody;
                Color color = taken ? new Color(0.7f, 0.7f, 0.7f, 0.7f) : Warn;
                string text = PartName(part);
                float textWidth = smallCenter.CalcSize(new GUIContent(text)).x + 16f;
                var rect = new Rect(g.x - textWidth * 0.5f, g.y - 14f, textWidth, 28f);
                for (int guard = 0; guard < 4 && Overlaps(rect); guard++) rect.y -= 30f;
                placedLabels.Add(rect);
                Shadow(rect, text, smallCenter, color);
            }
        }

        bool Overlaps(Rect rect)
        {
            foreach (Rect other in placedLabels)
            {
                if (rect.Overlaps(other)) return true;
            }
            return false;
        }

        void DrawDebug()
        {
            Vector2 moments = rig.Moments.Value;
            float tilt = rig.BeamPivot != null ? Mathf.DeltaAngle(0f, rig.BeamPivot.localEulerAngles.x) : 0f;
            float yaw = rig.Turntable != null ? rig.Turntable.localEulerAngles.y : 0f;
            float needed = Mathf.Max(0f, (moments.x - rig.SandbagMoment) / Mathf.Max(1f, rig.CounterweightMass));
            float standing = Mathf.Max(0f, (moments.y - rig.SandbagMoment) / Mathf.Max(1f, rig.CounterweightMass));
            string[] lines =
            {
                "RIG (F2)",
                $"Gauge {rig.Gauge.Value:+0.00;-0.00}    tilt {tilt:+0.0;-0.0}°    yaw {yaw:0}°",
                $"Front {moments.x:0} kg·m    back {moments.y:0} kg·m (sandbags {rig.SandbagMoment:0})",
                $"Rope {rig.RopeLength.Value:0.00} m    pull {rig.TipPull.Value:0} N",
                rig.HasCounterweight
                    ? $"Counterweight at ~{standing:0.0} m, balanced at ~{needed:0.0} m (back end {rig.BackArmMax:0.0} m)"
                    : $"No counterweight (balanced at ~{needed:0.0} m)",
            };
            var panel = new Rect(20f, 300f, 560f, lines.Length * 26f + 16f);
            Box(panel, new Color(0f, 0f, 0f, 0.7f));
            float y = panel.y + 8f;
            foreach (string line in lines)
            {
                Shadow(new Rect(panel.x + 12f, y, panel.width - 24f, 26f), line, small, Color.white);
                y += 26f;
            }
        }

        // ================================================================== helpers

        bool WorldToGui(Camera cam, Vector3 world, out Vector2 gui)
        {
            Vector3 sp = cam.WorldToScreenPoint(world);
            gui = new Vector2(sp.x / scale, (Screen.height - sp.y) / scale);
            return sp.z > 0f;
        }

        static void Box(Rect rect, Color color)
        {
            Color old = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = old;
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
            label = new GUIStyle(GUI.skin.label) { fontSize = 20, wordWrap = false, alignment = TextAnchor.MiddleLeft };
            label.normal.textColor = Color.white;
            labelBold = new GUIStyle(label) { fontStyle = FontStyle.Bold };
            small = new GUIStyle(label) { fontSize = 17 };
            smallBold = new GUIStyle(small) { fontStyle = FontStyle.Bold };
            smallCenter = new GUIStyle(smallBold) { alignment = TextAnchor.MiddleCenter };
            title = new GUIStyle(labelBold) { fontSize = 24 };
            stamp = new GUIStyle(labelBold) { fontSize = 72, alignment = TextAnchor.MiddleCenter };
            banner = new GUIStyle(labelBold) { fontSize = 30, alignment = TextAnchor.MiddleCenter };
        }
    }
}
