using UnityEngine;
using UnityEngine.InputSystem;

namespace HumanCrane
{
    /// <summary>
    /// Local (this machine only) input. Actions are created in code so no input asset needs wiring.
    /// Created automatically the first time anything asks for <see cref="Instance"/>.
    ///
    /// Keyboard/mouse:  WASD move (walk), hold Left Shift run, mouse look, Space jump, E interact, hold R release,
    ///                  hold Right Mouse brace (+ W/S hand winding), Q / Middle Mouse ping,
    ///                  hold Backspace reset load, mouse wheel zoom, Esc menu, F1 help,
    ///                  hold T walkie-talkie, hold V push-to-talk, M mute mic.
    ///                  Crane rig: C / Left Ctrl crouch (Counterweight), mouse wheel raise / lower the hook (when you
    ///                  run the winch from the hook), Tab next camera view (wide / spotter), F swap parts.
    /// Gamepad:         left stick move, click left stick to run (until you stop), right stick look, A jump, X interact,
    ///                  hold B release, LT brace (+ left stick winding), RB ping, hold Select reset load, Start menu,
    ///                  hold LB walkie-talkie, hold D-pad down push-to-talk, D-pad up mute mic.
    ///                  Crane rig: click right stick crouch, RT / LT raise / lower the hook, Y next camera view,
    ///                  D-pad right swap parts.
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public class LocalInput : MonoBehaviour
    {
        static LocalInput instance;

        public static LocalInput Instance
        {
            get
            {
                if (instance == null)
                {
                    var go = new GameObject("[LocalInput]");
                    DontDestroyOnLoad(go);
                    instance = go.AddComponent<LocalInput>();
                }
                return instance;
            }
        }

        /// <summary>True if the input object already exists (use during shutdown to avoid re-creating it).</summary>
        public static bool Exists => instance != null;

        /// <summary>True while the player is "in game" (cursor locked). False while a menu is open.</summary>
        public bool GameplayEnabled { get; private set; }

        InputAction move, look, lookStick, jump, interact, release, brace, run, runToggle, ping, resetLoad, zoom, menu, help;
        InputAction radio, pushToTalk, voiceMute;
        InputAction crouch, winchUp, winchDown, wideView, swap;
        bool gamepadRun; // left stick click: run until the stick is let go

        // Mouse wheel as a winch: each notch runs the winch for a moment (up = raise, down = lower).
        const float WheelWinchTime = 0.3f;
        float wheelWinchSign;
        float wheelWinchUntil;

        void Awake()
        {
            if (instance != null && instance != this)
            {
                Destroy(gameObject);
                return;
            }
            instance = this;
            CreateActions();
        }

        void OnDestroy()
        {
            if (instance != this) return;
            DisposeAction(move); DisposeAction(look); DisposeAction(lookStick); DisposeAction(jump);
            DisposeAction(interact); DisposeAction(release); DisposeAction(brace); DisposeAction(ping);
            DisposeAction(run); DisposeAction(runToggle);
            DisposeAction(resetLoad); DisposeAction(zoom); DisposeAction(menu); DisposeAction(help);
            DisposeAction(radio); DisposeAction(pushToTalk); DisposeAction(voiceMute);
            DisposeAction(crouch); DisposeAction(winchUp); DisposeAction(winchDown); DisposeAction(wideView);
            DisposeAction(swap);
            instance = null;
        }

        static void DisposeAction(InputAction action)
        {
            if (action == null) return;
            action.Disable();
            action.Dispose();
        }

        void CreateActions()
        {
            move = new InputAction("Move", InputActionType.Value);
            move.AddCompositeBinding("2DVector")
                .With("Up", "<Keyboard>/w").With("Down", "<Keyboard>/s")
                .With("Left", "<Keyboard>/a").With("Right", "<Keyboard>/d");
            move.AddCompositeBinding("2DVector")
                .With("Up", "<Keyboard>/upArrow").With("Down", "<Keyboard>/downArrow")
                .With("Left", "<Keyboard>/leftArrow").With("Right", "<Keyboard>/rightArrow");
            move.AddBinding("<Gamepad>/leftStick");

            look = new InputAction("Look", InputActionType.Value, "<Mouse>/delta");
            lookStick = new InputAction("LookStick", InputActionType.Value, "<Gamepad>/rightStick");

            jump = Button("Jump", "<Keyboard>/space", "<Gamepad>/buttonSouth");
            interact = Button("Interact", "<Keyboard>/e", "<Gamepad>/buttonWest");
            release = Button("Release", "<Keyboard>/r", "<Gamepad>/buttonEast");
            // Right mouse only: bracing and hand winding. Left Shift is running.
            brace = Button("Brace", "<Mouse>/rightButton", "<Gamepad>/leftTrigger");
            run = Button("Run", "<Keyboard>/leftShift");
            runToggle = Button("RunToggle", "<Gamepad>/leftStickPress");
            ping = Button("Ping", "<Keyboard>/q", "<Mouse>/middleButton", "<Gamepad>/rightShoulder");
            resetLoad = Button("ResetLoad", "<Keyboard>/backspace", "<Gamepad>/select");
            zoom = new InputAction("Zoom", InputActionType.Value, "<Mouse>/scroll/y");
            menu = Button("Menu", "<Keyboard>/escape", "<Keyboard>/P", "<Gamepad>/start");
            
            help = Button("Help", "<Keyboard>/f1");
            radio = Button("Radio", "<Keyboard>/t", "<Gamepad>/leftShoulder");
            pushToTalk = Button("PushToTalk", "<Keyboard>/v", "<Gamepad>/dpad/down");
            voiceMute = Button("VoiceMute", "<Keyboard>/m", "<Gamepad>/dpad/up");

            // Crane rig
            crouch = Button("Crouch", "<Keyboard>/c", "<Keyboard>/leftCtrl", "<Gamepad>/rightStickPress");
            winchUp = new InputAction("WinchUp", InputActionType.Value, "<Gamepad>/rightTrigger");
            winchDown = new InputAction("WinchDown", InputActionType.Value, "<Gamepad>/leftTrigger");
            wideView = Button("WideView", "<Keyboard>/tab", "<Gamepad>/buttonNorth");
            swap = Button("SwapParts", "<Keyboard>/f", "<Gamepad>/dpad/right");

            move.Enable(); look.Enable(); lookStick.Enable(); jump.Enable(); interact.Enable(); release.Enable();
            brace.Enable(); run.Enable(); runToggle.Enable();
            ping.Enable(); resetLoad.Enable(); zoom.Enable(); menu.Enable(); help.Enable();
            radio.Enable(); pushToTalk.Enable(); voiceMute.Enable();
            crouch.Enable(); winchUp.Enable(); winchDown.Enable(); wideView.Enable(); swap.Enable();
        }

        static InputAction Button(string name, params string[] bindings)
        {
            var action = new InputAction(name, InputActionType.Button);
            foreach (string b in bindings) action.AddBinding(b);
            return action;
        }

        void Update()
        {
            // Esc / Start toggles between gameplay and menu (cursor unlocked).
            // Going back into gameplay only makes sense once we have a player in the world.
            if (menu.WasPressedThisFrame())
            {
                if (GameplayEnabled) SetGameplayEnabled(false);
                else if (PlayerController.Local != null) SetGameplayEnabled(true);
            }

            if (runToggle.WasPressedThisFrame()) gamepadRun = !gamepadRun;
            if (gamepadRun && move.ReadValue<Vector2>().sqrMagnitude < 0.04f) gamepadRun = false;

            float wheel = GameplayEnabled ? zoom.ReadValue<float>() : 0f;
            if (Mathf.Abs(wheel) > 0.01f)
            {
                float sign = Mathf.Sign(wheel);
                bool running = Time.unscaledTime < wheelWinchUntil;
                if (running && sign != wheelWinchSign)
                {
                    wheelWinchUntil = 0f; // a notch the other way stops at once ("down, down, STOP!")
                }
                else
                {
                    // More notches the same way keep it running (up to about a second).
                    wheelWinchUntil = running ? wheelWinchUntil + WheelWinchTime * 0.5f : Time.unscaledTime + WheelWinchTime;
                    wheelWinchUntil = Mathf.Min(wheelWinchUntil, Time.unscaledTime + WheelWinchTime * 3f);
                    wheelWinchSign = sign;
                }
            }
        }

        public void SetGameplayEnabled(bool enabled)
        {
            GameplayEnabled = enabled;
            Cursor.lockState = enabled ? CursorLockMode.Locked : CursorLockMode.None;
            Cursor.visible = !enabled;
        }

        void OnApplicationFocus(bool hasFocus)
        {
            // Re-apply the lock when the window regains focus (the editor drops it on focus loss).
            if (hasFocus && GameplayEnabled)
            {
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
            }
        }

        // ---- Gameplay reads (zero while a menu is open) ----

        public Vector2 Move => GameplayEnabled ? Vector2.ClampMagnitude(move.ReadValue<Vector2>(), 1f) : Vector2.zero;
        public Vector2 LookDelta => GameplayEnabled ? look.ReadValue<Vector2>() : Vector2.zero;
        public Vector2 LookStick => GameplayEnabled ? lookStick.ReadValue<Vector2>() : Vector2.zero;
        public float Zoom => GameplayEnabled ? zoom.ReadValue<float>() : 0f;
        public bool JumpPressed => GameplayEnabled && jump.WasPressedThisFrame();
        public bool InteractPressed => GameplayEnabled && interact.WasPressedThisFrame();
        public bool ReleaseHeld => GameplayEnabled && release.IsPressed();
        public bool BraceHeld => GameplayEnabled && brace.IsPressed();
        public bool RunHeld => GameplayEnabled && (run.IsPressed() || gamepadRun);
        public bool PingPressed => GameplayEnabled && ping.WasPressedThisFrame();
        public bool ResetLoadHeld => GameplayEnabled && resetLoad.IsPressed();

        // ---- Crane rig reads (zero while a menu is open) ----

        public bool CrouchHeld => GameplayEnabled && crouch.IsPressed();
        /// <summary>Tab / Y: the next crane camera view (Hook: close → wide → spotter; Winch: side → spotter).</summary>
        public bool WideViewPressed => GameplayEnabled && wideView.WasPressedThisFrame();
        /// <summary>F / D-pad right: the crew swaps parts (between lifts).</summary>
        public bool SwapPressed => GameplayEnabled && swap.WasPressedThisFrame();

        /// <summary>Gamepad triggers + mouse wheel as a winch lever: +1 raise the hook, -1 lower it.</summary>
        public float WinchLever
        {
            get
            {
                if (!GameplayEnabled) return 0f;
                float value = winchUp.ReadValue<float>() - winchDown.ReadValue<float>();
                if (Time.unscaledTime < wheelWinchUntil) value += wheelWinchSign;
                return Mathf.Clamp(value, -1f, 1f);
            }
        }

        // ---- Always-available reads ----

        public bool HelpPressed => help.WasPressedThisFrame();

        // Voice keys stay live while a menu is open, so players can keep talking on the end screen / Esc menu.
        public bool RadioHeld => radio.IsPressed();
        public bool PushToTalkHeld => pushToTalk.IsPressed();
        public bool VoiceMutePressed => voiceMute.WasPressedThisFrame();
    }
}
