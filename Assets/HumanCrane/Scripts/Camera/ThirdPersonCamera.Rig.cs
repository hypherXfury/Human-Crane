using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// Crane rig views (new GDD: "side-on gameplay camera that frames the whole rig, plus a closer hook camera",
    /// and the Winch's "spotter view of the drop zone"):
    /// - Counterweight / Pivot / Winch: side-on view of the whole rig (beam, rope, hook). It follows the beam as it
    ///   turns and stays on the side it started on. Mouse swings it around a bit (±80°), wheel zooms.
    /// - Hook: a steady camera on the hook player that keeps the horizon level (it never rolls, and only tilts between
    ///   a few degrees and about 30° down) and looks a little past the hook toward what matters: the load to pick up,
    ///   or, with a load on, the drop zone it goes to (client feedback: no more looking straight up or straight down).
    ///   It turns slowly toward that target; the mouse looks around, and a couple of seconds after you let go of it,
    ///   the view swings back.
    /// - All rig views keep their distance: only the wheel zooms them (eased). They never jump in because something
    ///   passed behind the camera or pull back by themselves (playtest: "the camera zooms in and out on its own"); a
    ///   wall behind the camera is simply looked through.
    /// - Spotter: the drop zone from above and in front, with the load coming in (and its drop line). Whoever runs the
    ///   winch has it: the Winch, or the Hook when the winch is merged into the Hook (two players).
    /// Tab / Y steps through the views the part has: Hook → wide (side) → spotter; Winch → side → spotter.
    /// While the crane goes over, the crew that was on it keeps the side view to watch the crash.
    /// </summary>
    public partial class ThirdPersonCamera
    {
        [Header("Crane rig views")]
        [Tooltip("Distance (m) of the side-on view that frames the whole rig.")]
        [SerializeField] float rigViewDistance = 11f;
        [SerializeField] float rigViewMinDistance = 6f;
        [SerializeField] float rigViewMaxDistance = 22f;
        [SerializeField] float rigViewPitch = 16f;
        [Tooltip("Distance (m) of the Hook camera behind the hook (the wheel changes it when it doesn't run the winch).")]
        [SerializeField] float hookViewDistance = 5.5f;
        [Tooltip("Farthest (m) the wheel zooms the Hook camera out.")]
        [SerializeField] float hookViewMaxDistance = 12f;
        [Tooltip("How far (m) past the hook, toward the load or the drop zone, the Hook camera looks. The camera's " +
                 "distance never changes with it.")]
        [SerializeField] float hookLookAhead = 1.5f;
        [Tooltip("How quickly (1/s) a rig view eases to the distance the wheel picked.")]
        [SerializeField] float rigZoomSharpness = 6f;
        [Tooltip("Hook camera tilt (degrees, looking down): kept shallow so the horizon stays in view while you swing.")]
        [SerializeField] float hookPitchMin = 4f;
        [SerializeField] float hookPitchMax = 32f;
        [SerializeField] float hookPitchStart = 16f;
        [Tooltip("Seconds without mouse movement before the Hook camera swings back to look past you at the target.")]
        [SerializeField] float hookRecenterDelay = 2f;
        [Tooltip("How quickly the Hook camera follows the swinging player (lower = steadier, less motion sickness).")]
        [SerializeField] float hookFollowSharpness = 3.5f;
        [Tooltip("Distance (m) of the spotter view from the drop zone.")]
        [SerializeField] float spotterDistance = 8f;
        [Tooltip("How steeply (degrees) the spotter view looks down at the drop zone.")]
        [SerializeField] float spotterPitch = 42f;

        enum RigView { None, Side, Hook, Spotter }

        RigView rigView;
        int viewStep;               // which of the part's views Tab has picked
        RigPart lastPart;
        bool crashView;             // was on the crane when it went over
        float rigSide = 1f;         // which side of the beam the side view looks from
        float rigBaseYaw;
        float rigYawOffset;
        float rigDistance = -1f, rigDistanceNow = -1f;
        float hookDistance = -1f;
        float spotDistanceShown = -1f;
        float spotYawOffset, spotPitchNow, spotDistanceNow = -1f;
        float hookBaseYaw, hookYawOffset, hookPitchNow, hookFrameDistance, lastHookLook = -100f;
        Vector3 rigFocus;

        /// <summary>True while a crane rig view is on (the local player has a part).</summary>
        public bool InRigView => rigView != RigView.None;
        /// <summary>The Hook's wide (side-on) view is on.</summary>
        public bool WideView => rigView == RigView.Side && lastPart == RigPart.Hook;
        /// <summary>The spotter view of the drop zone is on.</summary>
        public bool InSpotterView => rigView == RigView.Spotter;

        bool UpdateRigCamera(PlayerController player, LocalInput input, Vector2 look, float wheel, float dt)
        {
            CraneRig rig = CraneRig.Instance;
            bool hasRig = rig != null && rig.IsSpawned && rig.BeamPivot != null && rig.Tip != null;
            RigPart part = hasRig ? rig.SeatOf(player.OwnerClientId) : RigPart.None;

            // Thrown off by a tip-over: keep watching the crane go over (side view) until it stands up again.
            if (hasRig && rig.IsTipping && part == RigPart.None && lastPart != RigPart.None) crashView = true;
            if (!hasRig || !rig.IsTipping) crashView = false;

            if (part != lastPart && part != RigPart.None) viewStep = 0;
            if (part != RigPart.None || !crashView) lastPart = part;

            if (part == RigPart.None && !crashView)
            {
                if (rigView != RigView.None)
                {
                    rigView = RigView.None;
                    initialized = false; // over the shoulder again, snapped onto the worker
                }
                return false;
            }

            if (rigDistance < 0f) rigDistance = rigViewDistance;
            if (hookDistance < 0f) hookDistance = hookViewDistance;
            if (spotDistanceNow < 0f) spotDistanceNow = spotterDistance;

            RigView wanted = RigView.Side;
            if (!crashView)
            {
                ChallengeManager manager = ChallengeManager.Instance;
                DeliveryZone zone = manager != null && manager.IsSpawned ? manager.CurrentZone : null;
                bool spotter = zone != null && rig.Controls(player.OwnerClientId, RigPart.Winch);
                int count = (part == RigPart.Hook ? 2 : 1) + (spotter ? 1 : 0);
                if (input.WideViewPressed) viewStep = (viewStep + 1) % count;
                viewStep = Mathf.Clamp(viewStep, 0, count - 1);
                if (part == RigPart.Hook) wanted = viewStep == 0 ? RigView.Hook : viewStep == 1 ? RigView.Side : RigView.Spotter;
                else wanted = viewStep == 0 ? RigView.Side : RigView.Spotter;

                if (wanted == RigView.Spotter) SpotterView(rig, zone, look, wheel, dt);
                else if (wanted == RigView.Hook) HookView(player, look, wheel, dt);
                else SideView(rig, look, wheel, dt);
            }
            else
            {
                SideView(rig, look, wheel, dt);
            }

            initialized = false;
            lastFollowed = null;
            return true;
        }

        void SideView(CraneRig rig, Vector2 look, float wheel, float dt)
        {
            Vector3 forward = rig.BeamForwardFlat;
            float beamYaw = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
            if (rigView != RigView.Side)
            {
                // Start on the side of the beam the camera is already on, at about the current angle.
                float fromRight = Mathf.Abs(Mathf.DeltaAngle(yaw, beamYaw + 90f));
                float fromLeft = Mathf.Abs(Mathf.DeltaAngle(yaw, beamYaw - 90f));
                rigSide = fromRight <= fromLeft ? 1f : -1f;
                rigBaseYaw = beamYaw + 90f * rigSide;
                rigYawOffset = Mathf.Clamp(Mathf.DeltaAngle(rigBaseYaw, yaw), -45f, 45f);
                pitch = Mathf.Clamp(Mathf.Max(pitch, rigViewPitch), 5f, 45f);
                if (rigView == RigView.None) rigFocus = RigFocus(rig);
                rigDistanceNow = rigDistance;
                rigView = RigView.Side;
            }

            rigYawOffset = Mathf.Clamp(rigYawOffset + look.x, -80f, 80f);
            pitch = Mathf.Clamp(pitch - look.y, 5f, 45f);
            if (Mathf.Abs(wheel) > 0.01f)
            {
                rigDistance = Mathf.Clamp(rigDistance - Mathf.Sign(wheel) * 1f, rigViewMinDistance, rigViewMaxDistance);
            }

            // Follow the beam round (softly), stay side-on to it.
            rigBaseYaw = Mathf.LerpAngle(rigBaseYaw, beamYaw + 90f * rigSide, 1f - Mathf.Exp(-3f * dt));
            yaw = Mathf.Repeat(rigBaseYaw + rigYawOffset, 360f);
            rigFocus = Vector3.Lerp(rigFocus, RigFocus(rig), 1f - Mathf.Exp(-4f * dt));

            // Fixed distance (only the wheel zooms, eased): no jumping in for whatever passes behind the camera.
            rigDistanceNow = Mathf.Lerp(rigDistanceNow, rigDistance, 1f - Mathf.Exp(-rigZoomSharpness * dt));
            Quaternion rotation = Quaternion.Euler(pitch, yaw, 0f);
            transform.SetPositionAndRotation(rigFocus + rotation * Vector3.back * rigDistanceNow, rotation);
        }

        /// <summary>Between the post top and the tip, pulled down toward the hook: the whole rig in frame.</summary>
        static Vector3 RigFocus(CraneRig rig)
        {
            Vector3 beam = Vector3.Lerp(rig.BeamPivot.position, rig.Tip.position, 0.35f);
            return Vector3.Lerp(beam, rig.VisualHookRopePoint(), 0.35f);
        }

        void HookView(PlayerController player, Vector2 look, float wheel, float dt)
        {
            CraneRig rig = CraneRig.Instance;
            Vector3 hook = player.transform.position + Vector3.up * 1.2f;
            bool hasTarget = HookFrameTarget(rig, hook, out Vector3 target);
            Vector3 toTarget = target - hook;
            var flat = new Vector3(toTarget.x, 0f, toTarget.z);
            bool aim = hasTarget && flat.sqrMagnitude > 1f; // right above it: keep the current direction
            float aimYaw = aim ? Mathf.Atan2(flat.x, flat.z) * Mathf.Rad2Deg : hookBaseYaw;

            if (rigView != RigView.Hook)
            {
                // Start where the camera already looks (no snap); it swings round to the target once the mouse rests.
                hookBaseYaw = aim ? aimYaw : yaw;
                hookYawOffset = Mathf.DeltaAngle(hookBaseYaw, yaw);
                hookPitchNow = Mathf.Clamp(hookPitchStart, hookPitchMin, hookPitchMax);
                hookFrameDistance = hookDistance;
                rigFocus = hook;
                lastHookLook = Time.time;
                rigView = RigView.Hook;
            }

            if (Mathf.Abs(look.x) > 0.01f || Mathf.Abs(look.y) > 0.01f) lastHookLook = Time.time;
            hookYawOffset = Mathf.DeltaAngle(0f, hookYawOffset + look.x);
            hookPitchNow = Mathf.Clamp(hookPitchNow - look.y, hookPitchMin, hookPitchMax);
            if (Time.time - lastHookLook > hookRecenterDelay) hookYawOffset = Mathf.Lerp(hookYawOffset, 0f, 1f - Mathf.Exp(-0.9f * dt));
            if (Mathf.Abs(wheel) > 0.01f) hookDistance = Mathf.Clamp(hookDistance - Mathf.Sign(wheel) * 0.6f, 3f, Mathf.Max(3f, hookViewMaxDistance));

            // Turn slowly toward the target, so a swinging hook doesn't spin the view.
            hookBaseYaw = Mathf.LerpAngle(hookBaseYaw, aimYaw, 1f - Mathf.Exp(-1.2f * dt));
            yaw = Mathf.Repeat(hookBaseYaw + hookYawOffset, 360f);
            pitch = hookPitchNow;

            // Look a little past the hook toward the target, from a fixed distance: the camera sits behind the hook, so
            // the target ahead stays in frame, and the view never zooms by itself.
            Vector3 focus = hasTarget ? hook + Vector3.ClampMagnitude(toTarget * 0.4f, hookLookAhead) : hook;
            hookFrameDistance = Mathf.Lerp(hookFrameDistance, hookDistance, 1f - Mathf.Exp(-rigZoomSharpness * dt));

            // Steady: follows softly (softer still up and down).
            float k = 1f - Mathf.Exp(-hookFollowSharpness * dt);
            float kv = 1f - Mathf.Exp(-hookFollowSharpness * 0.6f * dt);
            rigFocus = new Vector3(Mathf.Lerp(rigFocus.x, focus.x, k), Mathf.Lerp(rigFocus.y, focus.y, kv), Mathf.Lerp(rigFocus.z, focus.z, k));

            Quaternion rotation = Quaternion.Euler(pitch, yaw, 0f); // never rolls: the horizon stays level
            transform.SetPositionAndRotation(rigFocus + rotation * Vector3.back * hookFrameDistance, rotation);
        }

        /// <summary>
        /// What the Hook camera keeps in frame besides the hook: with a load on, the drop zone it goes to; with empty
        /// hands, the load to pick up. False when there is nothing (outside a job).
        /// </summary>
        static bool HookFrameTarget(CraneRig rig, Vector3 hook, out Vector3 target)
        {
            target = hook;
            ChallengeManager manager = ChallengeManager.Instance;
            bool job = manager != null && manager.IsSpawned && manager.Phase.Value == ChallengePhase.Running;
            Load held = rig != null ? rig.VisibleHeldLoad : null;
            if (held != null)
            {
                DeliveryZone zone = job ? manager.CurrentZone : null;
                if (zone == null) return false;
                target = zone.Center;
                return true;
            }
            Load next = job ? manager.CurrentLoad : null;
            if (next == null || next.IsBroken || next.IsPlaced) return false;
            target = next.VisualCenter;
            return true;
        }

        /// <summary>
        /// The drop zone from above, looking from the crane's side (so the load comes in toward the camera's view).
        /// Mouse swings it round the zone (±75°) and tilts it; the wheel zooms when it doesn't run the winch.
        /// </summary>
        void SpotterView(CraneRig rig, DeliveryZone zone, Vector2 look, float wheel, float dt)
        {
            Vector3 focus = zone.Center + Vector3.up * 0.3f;
            Vector3 toZone = focus - (rig.Turntable != null ? rig.Turntable.position : rig.transform.position);
            toZone.y = 0f;
            float baseYaw = toZone.sqrMagnitude > 0.01f ? Mathf.Atan2(toZone.x, toZone.z) * Mathf.Rad2Deg : yaw;
            if (rigView != RigView.Spotter)
            {
                spotYawOffset = 25f;
                spotPitchNow = spotterPitch;
                rigFocus = focus;
                spotDistanceShown = spotDistanceNow;
                rigView = RigView.Spotter;
            }

            spotYawOffset = Mathf.Clamp(spotYawOffset + look.x, -75f, 75f);
            spotPitchNow = Mathf.Clamp(spotPitchNow - look.y, 15f, 80f);
            if (Mathf.Abs(wheel) > 0.01f) spotDistanceNow = Mathf.Clamp(spotDistanceNow - Mathf.Sign(wheel) * 1f, 5f, 18f);

            rigFocus = Vector3.Lerp(rigFocus, focus, 1f - Mathf.Exp(-4f * dt));
            yaw = Mathf.Repeat(baseYaw + spotYawOffset, 360f);
            pitch = spotPitchNow;
            spotDistanceShown = Mathf.Lerp(spotDistanceShown, spotDistanceNow, 1f - Mathf.Exp(-rigZoomSharpness * dt));
            Quaternion rotation = Quaternion.Euler(pitch, yaw, 0f);
            transform.SetPositionAndRotation(rigFocus + rotation * Vector3.back * spotDistanceShown, rotation);
        }
    }
}
