using System.Collections;
using Unity.Netcode;
using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// F9 in the Balcony Job, hosting alone: a scripted demo run, for recording a gameplay video (the client asked for
    /// a one-minute video; playing it cleanly on a trackpad is too fiddly). It plays the solo lift through the normal
    /// controls, as if keys were pressed (<see cref="LocalInput.SetDemoInput"/>), so everything on screen is the real
    /// game running:
    /// 1. a fresh job; a look at the crane; walk round to the climbing pegs; "[E] Take the COUNTERWEIGHT";
    /// 2. on the beam: raise the hook block, turn to the truck, lower it onto the crate's ring, E to hook it;
    /// 3. reel in while walking back to balance (a little back heavy lifts the tip), swing past the client's car to
    ///    the balcony, lower it into the green zone and hold still: LIFT 1 DONE;
    /// 4. turn back, hook the glass cabinet, lift it, then walk too far back: the gauge goes red and the crane tips
    ///    over (hard hat lost, crew launched, the cabinet cracks); the crane stands itself up again.
    /// About a minute. F9 again stops it, and so does any step that takes far too long (it says which).
    /// Each step steers by what it measures (the beam's turn, the hook's height, the gauge), not by timings, so small
    /// tuning changes don't break it. It only drives the local player; the host simulates as usual.
    /// </summary>
    [DefaultExecutionOrder(-90)] // after LocalInput, before the player reads its input
    public class DemoPilot : MonoBehaviour
    {
        [Tooltip("Seconds looking at the crane before walking to it.")]
        [SerializeField] float introSeconds = 2.5f;
        [Tooltip("Seconds of the crane standing up again at the end, before the controls are handed back.")]
        [SerializeField] float outroSeconds = 3f;
        [Tooltip("Seconds any one step may take before the demo gives up and hands the controls back.")]
        [SerializeField] float stepTimeout = 25f;
        [Tooltip("Gauge the Counterweight holds while a load hangs (a little back heavy tips the beam up and lifts the load).")]
        [SerializeField] float leanBackGauge = -0.35f;
        [Tooltip("How high (m) the bottom of a carried load is lifted before swinging (the car's roof is at 1.4 m, the " +
                 "balcony railing at 1.2 m).")]
        [SerializeField] float carryBottomHeight = 1.8f;
        [Tooltip("How far (m) above a load's ring the empty hook block is carried.")]
        [SerializeField] float blockClearance = 0.6f;
        [Tooltip("Turn speed (degrees/s) the steering plans with: CraneRig → Max Turn Speed.")]
        [SerializeField] float turnSpeed = 24f;
        [Tooltip("Turn braking (degrees/s²) the steering plans with: CraneRig → Turn Acceleration.")]
        [SerializeField] float turnBraking = 30f;
        [Tooltip("How quickly the camera turns toward where the demo looks (1/s).")]
        [SerializeField] float cameraTurnSharpness = 3f;

        const float Gravity = 9.81f;

        DemoInputFrame frame;
        bool pressInteract;
        CraneRig rig;
        ChallengeManager manager;
        PlayerController me;
        Coroutine running;
        float lastBeamYaw, beamYawRate;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            if (FindAnyObjectByType<DemoPilot>() != null) return;
            var go = new GameObject("[DemoPilot]");
            DontDestroyOnLoad(go);
            go.AddComponent<DemoPilot>();
        }

        void Update()
        {
            if (!LocalInput.Instance.DemoRunPressed) return;
            if (running != null) Stop("Demo run stopped.");
            else TryStart();
        }

        void OnDisable()
        {
            if (running != null && LocalInput.Exists) LocalInput.Instance.ClearDemoInput();
            running = null;
        }

        void TryStart()
        {
            rig = CraneRig.Instance;
            manager = ChallengeManager.Instance;
            me = PlayerController.Local;
            NetworkManager network = NetworkManager.Singleton;
            string problem = null;
            if (rig == null || !rig.IsSpawned || rig.HookBlock == null) problem = "the demo run is for the Balcony Job scene (no crane here)";
            else if (manager == null || !manager.IsSpawned || manager.Current == null || !manager.Current.HasLifts) problem = "no crane job is loaded";
            else if (me == null || network == null || !network.IsServer) problem = "host a game first";
            else if (PlayerController.All.Count != 1) problem = "the demo run is solo: host with nobody else joined";
            if (problem != null)
            {
                Debug.Log("[DemoPilot] " + problem);
                GameHUD.Toast("Demo run: " + problem, new Color(1f, 0.8f, 0.3f));
                return;
            }
            Debug.Log("[DemoPilot] Demo run started (F9 stops it).");
            running = StartCoroutine(RunDemo());
        }

        void Stop(string message)
        {
            if (running != null) StopCoroutine(running);
            running = null;
            LocalInput.Instance.ClearDemoInput();
            Debug.Log("[DemoPilot] " + message);
            GameHUD.Toast(message, new Color(1f, 0.8f, 0.3f));
        }

        // ================================================================== the run

        IEnumerator RunDemo()
        {
            ulong myId = me.OwnerClientId;

            // 0. A fresh job (everything back at the start), then a look at the crane.
            manager.ServerStartChallenge(manager.CurrentIndex.Value);
            lastBeamYaw = BeamYaw();
            float until = Time.time + 1f + introSeconds;
            while (Time.time < until)
            {
                Begin();
                AimCamera(rig.Turntable.position + Vector3.up * 2f);
                Send();
                yield return null;
            }

            // 1. Walk round to the climbing pegs (by a point beside the post, so the walk doesn't brush it).
            Vector3 post = Flat(rig.Turntable.position);
            Vector3 pegs = Flat(rig.StationPoint(RigPart.Counterweight));
            Vector3 outward = (pegs - post).sqrMagnitude > 0.01f ? (pegs - post).normalized : Vector3.forward;
            Vector3 approach = pegs + outward * 0.9f;
            Vector3 fromPost = Flat(me.transform.position) - post;
            Vector3 side = fromPost.normalized + outward;
            side = side.sqrMagnitude > 0.01f ? side.normalized : Vector3.Cross(Vector3.up, outward);
            foreach (Vector3 target in new[] { post + side * 1.8f, approach })
            {
                until = Time.time + stepTimeout;
                while (FlatDistance(me.transform.position, target) > 0.3f)
                {
                    if (Time.time > until) { Stop("Demo run stopped: walking to the pegs took too long."); yield break; }
                    Begin();
                    WalkToward(target);
                    Send();
                    yield return null;
                }
            }

            // 2. Face the pegs (the HUD shows "[E] Take the COUNTERWEIGHT") and climb on.
            until = Time.time + 1.4f;
            while (Time.time < until)
            {
                Begin();
                AimCamera(rig.StationPoint(RigPart.Counterweight));
                Send();
                yield return null;
            }
            Begin();
            PlayerInteraction interaction = PlayerInteraction.Local;
            if (interaction != null && interaction.RigTarget == RigPart.Counterweight) pressInteract = true;
            else rig.RequestMountRpc(RigPart.Counterweight);
            Send();
            until = Time.time + 3f;
            while (rig.SeatOf(myId) != RigPart.Counterweight)
            {
                if (Time.time > until) { Stop("Demo run stopped: couldn't climb on as the Counterweight."); yield break; }
                Begin();
                Send();
                yield return null;
            }
            until = Time.time + 1.5f; // the controls card
            while (Time.time < until)
            {
                Begin();
                Send();
                yield return null;
            }

            // 3. Lift 1: the crate.
            Load crate = manager.CurrentLoad;
            if (crate == null) { Stop("Demo run stopped: no load for the first lift."); yield break; }
            IEnumerator step = HookLoad(crate);
            while (step.MoveNext()) yield return step.Current;
            if (running == null) yield break;

            step = LiftLoad(crate, leanBackGauge, carryBottomHeight);
            while (step.MoveNext()) yield return step.Current;
            if (running == null) yield break;

            // Swing round to the balcony (the short way, over the client's car), then wait for the swing to settle.
            DeliveryZone zone = manager.CurrentZone;
            if (zone == null) { Stop("Demo run stopped: no green zone for the first lift."); yield break; }
            float zoneYaw = YawTo(zone.Center);
            until = Time.time + stepTimeout;
            float steadySince = -1f;
            while (true)
            {
                if (Time.time > until) { Stop("Demo run stopped: turning to the balcony took too long."); yield break; }
                Begin();
                Balance(leanBackGauge);
                frame.WinchLever = 1f; // keep it up
                bool onTarget = SteerTurn(zoneYaw);
                Send();
                if (onTarget && steadySince < 0f) steadySince = Time.time;
                if (!onTarget) steadySince = -1f;
                bool calm = HorizontalSpeed(crate) < 0.5f;
                if (steadySince > 0f && (calm || Time.time - steadySince > 5f)) break;
                yield return null;
            }

            // Lower it into the zone until it rests, and hold still while the delivery counts.
            int lift = manager.CurrentLift.Value;
            float resting = (rig.HookBlock.Body.mass + 15f) * Gravity; // rope pull once the load stands on the floor
            until = Time.time + stepTimeout;
            while (manager.CurrentLift.Value == lift)
            {
                if (Time.time > until) { Stop("Demo run stopped: the crate wasn't delivered."); yield break; }
                Begin();
                Balance(0f); // level, so setting it down can't send the gauge red the other way
                SteerTurn(zoneYaw);
                frame.WinchLever = rig.TipPull.Value > resting ? -0.5f : 0f;
                Send();
                yield return null;
            }

            // LIFT 1 DONE: the hook lets go. Raise the empty hook block while the banner shows.
            Load cabinet = manager.CurrentLoad;
            if (cabinet == null || cabinet == crate) { Stop("Demo run finished (no second lift)."); yield break; }
            until = Time.time + 2f;
            while (Time.time < until)
            {
                Begin();
                Balance(leanBackGauge);
                SteerTurn(zoneYaw);
                HoldHeight(rig.HookBlock.SlingPoint.y, CraneRig.RingPoint(cabinet).y + blockClearance);
                Send();
                yield return null;
            }

            // 4. Lift 2: the glass cabinet. Hook it and lift it a little...
            step = HookLoad(cabinet);
            while (step.MoveNext()) yield return step.Current;
            if (running == null) yield break;

            float startBottom = cabinet.GetWorldBounds().min.y;
            float cabinetYaw = BeamYaw();
            until = Time.time + 4f;
            while (Time.time < until && cabinet.GetWorldBounds().min.y < startBottom + 0.5f)
            {
                Begin();
                Balance(0f);
                SteerTurn(cabinetYaw);
                frame.WinchLever = 1f;
                Send();
                yield return null;
            }

            // ...then the Counterweight overdoes it: runs to the back end, the gauge goes red, and over it goes.
            until = Time.time + 10f;
            while (!rig.IsTipping)
            {
                if (Time.time > until) { Stop("Demo run stopped: the crane didn't tip over."); yield break; }
                Begin();
                SteerTurn(cabinetYaw);
                frame.Move.y = -1f;
                frame.Run = true;
                Send();
                yield return null;
            }

            // The crash plays (no input); the crane stands itself up and the crew is back on.
            until = Time.time + 12f;
            while ((rig.IsTipping || rig.SeatOf(myId) == RigPart.None) && Time.time < until)
            {
                Begin();
                Send();
                yield return null;
            }
            until = Time.time + outroSeconds;
            while (Time.time < until)
            {
                Begin();
                Send();
                yield return null;
            }
            Stop("Demo run finished.");
        }

        /// <summary>
        /// Raise the empty hook block clear of the load, turn the beam over it, brace, lower the block onto the load's
        /// orange ring and press E. Retries a little lower if it didn't catch.
        /// </summary>
        IEnumerator HookLoad(Load load)
        {
            Vector3 ring = CraneRig.RingPoint(load);
            float loadYaw = YawTo(ring);
            float clear = ring.y + blockClearance;

            float until = Time.time + stepTimeout;
            while (true)
            {
                if (Time.time > until) { Stop($"Demo run stopped: turning to the {Name(load)} took too long."); yield break; }
                Begin();
                Balance(leanBackGauge);
                float slingY = rig.HookBlock.SlingPoint.y;
                HoldHeight(slingY, clear);
                // Turn once the block is off the ground (no dragging it across the lawn), and stop over the load.
                bool onTarget = slingY > 1f ? SteerTurn(loadYaw) : SteerTurn(BeamYaw());
                Send();
                if (onTarget && slingY > clear - 0.15f && Mathf.Abs(Mathf.DeltaAngle(BeamYaw(), loadYaw)) < 1.5f) break;
                yield return null;
            }

            for (int attempt = 0; attempt < 4; attempt++)
            {
                float wantY = ring.y + 0.3f - attempt * 0.12f;
                until = Time.time + 6f;
                while (Time.time < until)
                {
                    Begin();
                    Balance(leanBackGauge);
                    SteerTurn(loadYaw);
                    float slingY = rig.HookBlock.SlingPoint.y;
                    HoldHeight(slingY, wantY);
                    Send();
                    bool there = Mathf.Abs(slingY - wantY) < 0.12f;
                    bool still = rig.HookBlock.Body.linearVelocity.magnitude < 0.6f;
                    if (there && (still || until - Time.time < 3f)) break;
                    yield return null;
                }

                // E: "[E] Hook the crate".
                Begin();
                pressInteract = true;
                SteerTurn(loadYaw);
                Send();
                float wait = Time.time + 0.6f;
                while (Time.time < wait && rig.VisibleHeldLoad != load)
                {
                    Begin();
                    SteerTurn(loadYaw);
                    Send();
                    yield return null;
                }
                if (rig.VisibleHeldLoad == load) yield break;
            }
            Stop($"Demo run stopped: couldn't hook the {Name(load)}.");
        }

        /// <summary>Reel in while the Counterweight walks back to balance, until the load's bottom is high enough.</summary>
        IEnumerator LiftLoad(Load load, float gauge, float bottomHeight)
        {
            float loadYaw = BeamYaw();
            float until = Time.time + stepTimeout;
            float atTopSince = -1f;
            while (load.GetWorldBounds().min.y < bottomHeight)
            {
                if (Time.time > until) { Stop($"Demo run stopped: lifting the {Name(load)} took too long."); yield break; }
                bool atTop = rig.RopeLength.Value <= rig.MinRopeLength + 0.03f;
                if (atTop && atTopSince < 0f) atTopSince = Time.time;
                // Fully reeled in and still low: lean back further (raises the tip), then carry on regardless.
                float lean = atTopSince > 0f ? gauge - 0.2f : gauge;
                if (atTopSince > 0f && Time.time - atTopSince > 3f) break;
                Begin();
                Balance(lean);
                SteerTurn(loadYaw);
                frame.WinchLever = 1f;
                Send();
                yield return null;
            }
        }

        // ================================================================== one frame of input

        /// <summary>Starts this frame's input from nothing pressed (and keeps track of how fast the beam turns).</summary>
        void Begin()
        {
            frame = default;
            pressInteract = false;
            float yaw = BeamYaw();
            float dt = Mathf.Max(1e-4f, Time.deltaTime);
            float rate = Mathf.DeltaAngle(lastBeamYaw, yaw) / dt;
            beamYawRate = Mathf.Lerp(beamYawRate, rate, 1f - Mathf.Exp(-10f * dt));
            lastBeamYaw = yaw;
        }

        void Send()
        {
            LocalInput input = LocalInput.Instance;
            input.SetDemoInput(frame);
            if (pressInteract) input.PressDemoInteract();
        }

        /// <summary>Turns the camera toward a point, like a mouse would.</summary>
        void AimCamera(Vector3 point)
        {
            ThirdPersonCamera cam = ThirdPersonCamera.Instance;
            if (cam == null) return;
            Vector3 to = point - cam.transform.position;
            float flat = new Vector2(to.x, to.z).magnitude;
            if (flat < 0.1f) return;
            float wantYaw = Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg;
            float wantPitch = Mathf.Clamp(-Mathf.Atan2(to.y, flat) * Mathf.Rad2Deg, -15f, 35f);
            float k = 1f - Mathf.Exp(-cameraTurnSharpness * Time.deltaTime);
            float sensitivity = Mathf.Max(1e-4f, cam.MouseSensitivity);
            frame.Look = new Vector2(Mathf.DeltaAngle(cam.Yaw, wantYaw), -(wantPitch - cam.Pitch)) * (k / sensitivity);
        }

        /// <summary>WASD toward a point (camera-relative, like a player), looking where it goes.</summary>
        void WalkToward(Vector3 target)
        {
            Vector3 to = Flat(target) - Flat(me.transform.position);
            float distance = to.magnitude;
            if (distance < 0.01f) return;
            Vector3 direction = to / distance;
            ThirdPersonCamera cam = ThirdPersonCamera.Instance;
            float camYaw = cam != null ? cam.Yaw : 0f;
            Vector3 local = Quaternion.Euler(0f, -camYaw, 0f) * direction;
            frame.Move = new Vector2(local.x, local.z) * Mathf.Clamp01(distance / 0.6f + 0.35f);
            AimCamera(me.transform.position + direction * 6f + Vector3.up * 1.2f);
        }

        /// <summary>
        /// A / D to bring the beam round to <paramref name="targetYaw"/>, easing off so it stops there, and bracing
        /// (Right Mouse) once on target. True while it is on target and nearly still.
        /// </summary>
        bool SteerTurn(float targetYaw)
        {
            float error = Mathf.DeltaAngle(BeamYaw(), targetYaw);
            if (Mathf.Abs(error) < 1f)
            {
                frame.Brace = true;
                frame.Move.x = 0f;
            }
            else
            {
                float want = Mathf.Sign(error) * Mathf.Min(turnSpeed, Mathf.Sqrt(2f * turnBraking * Mathf.Abs(error)) * 0.8f);
                frame.Move.x = Mathf.Clamp(want / Mathf.Max(1f, turnSpeed), -1f, 1f);
            }
            return Mathf.Abs(error) < 1.5f && Mathf.Abs(beamYawRate) < 2f;
        }

        /// <summary>W / S on the beam to hold the gauge at <paramref name="target"/> (running when far off).</summary>
        void Balance(float target)
        {
            float error = rig.Gauge.Value - target; // + = too front heavy: walk back (S)
            if (Mathf.Abs(error) < 0.07f) return;
            frame.Move.y = -Mathf.Clamp(error * 3f, -1f, 1f);
            frame.Run = Mathf.Abs(error) > 0.35f;
        }

        /// <summary>The winch (wheel) to bring something on the rope from <paramref name="currentY"/> to <paramref name="targetY"/>.</summary>
        void HoldHeight(float currentY, float targetY)
        {
            float error = targetY - currentY; // + = too low: reel in
            frame.WinchLever = Mathf.Abs(error) < 0.06f ? 0f : Mathf.Clamp(error * 2.5f, -1f, 1f);
        }

        // ================================================================== measuring

        float BeamYaw()
        {
            if (rig == null) return 0f;
            Vector3 forward = rig.BeamForwardFlat;
            return Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
        }

        float YawTo(Vector3 point)
        {
            Vector3 to = point - rig.Turntable.position;
            return Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg;
        }

        static float HorizontalSpeed(Load load)
        {
            if (load == null || load.Body == null) return 0f;
            Vector3 v = load.Body.linearVelocity;
            return new Vector2(v.x, v.z).magnitude;
        }

        static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

        static float FlatDistance(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.x, a.z), new Vector2(b.x, b.z));

        static string Name(Load load) => load != null ? load.DisplayName.ToLowerInvariant() : "load";
    }
}
