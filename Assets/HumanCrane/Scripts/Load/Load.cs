using System.Collections.Generic;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;
using UnityEngine.Serialization;

namespace HumanCrane
{
    /// <summary>
    /// A liftable load (GDD 5.3): mass and center of mass come from the Rigidbody (plus an optional COM offset),
    /// rope sockets are child RopeAttachPoints (kind = LoadSocket), damage is applied on the host from impacts
    /// and hazards. Use the context menu "Apply Archetype Defaults" to get sensible values per archetype.
    /// Damage shows on the load itself (<see cref="LoadDamageVisuals"/>, added automatically). At max damage the load
    /// breaks apart, its ropes drop and the challenge fails; a restart brings it back whole. A challenge can limit that
    /// to fragile loads (<see cref="Challenge.OnlyFragileLoadsBreak"/>): the others then only cost points.
    /// Hitting a <see cref="ProtectedObject"/> (the client's car) costs points too. A delivered lift of a crane job is
    /// <see cref="Placed"/>: it stays where it was set down and can't be picked up again.
    ///
    /// Required on the same GameObject: NetworkObject, NetworkTransform, NetworkRigidbody, Rigidbody, collider(s).
    /// </summary>
    [RequireComponent(typeof(Rigidbody))]
    public class Load : NetworkBehaviour
    {
        public enum Archetype
        {
            BalancedCrate,
            LongBeam,
            Fragile
        }

        public static readonly List<Load> All = new List<Load>();

        [SerializeField] string displayName = "Crate";
        [SerializeField] Archetype archetype = Archetype.BalancedCrate;

        [Header("Center of mass")]
        [SerializeField] bool useCustomCenterOfMass;
        [Tooltip("Local-space center of mass (e.g. shift it to one end of a beam to make it awkward).")]
        [SerializeField] Vector3 customCenterOfMass;

        [Header("Damage (GDD 5.3 / 7 — forgiving by default)")]
        [SerializeField] float maxDamage = 100f;
        [Tooltip("Impacts slower than this (m/s) do no damage.")]
        [SerializeField] float safeImpactSpeed = 4f;
        [Tooltip("Damage per m/s above the safe speed.")]
        [SerializeField] float damagePerImpactSpeed = 6f;
        [Tooltip("Shows FRAGILE on the HUD. Fragile loads always break apart at max damage (and the challenge fails), and " +
                 "get there much sooner (Apply Archetype Defaults sets their damage values). Other loads break too, unless " +
                 "the challenge has Only Fragile Loads Break on.")]
        [SerializeField, FormerlySerializedAs("destroyedAtMaxDamage")] bool fragile;
        [Tooltip("Collisions with players never cause damage.")]
        [SerializeField] bool ignorePlayerImpacts = true;

        [Header("Feedback")]
        [Tooltip("Renderers that flash red when the load takes damage. Defaults to all child renderers.")]
        [SerializeField] Renderer[] flashRenderers;

        public NetworkVariable<float> Damage = new NetworkVariable<float>(0f);
        public NetworkVariable<bool> Destroyed = new NetworkVariable<bool>(false);
        /// <summary>Delivered (a finished lift of a crane job): frozen where it was set down, not grabbable.</summary>
        public NetworkVariable<bool> Placed = new NetworkVariable<bool>(false);

        public string DisplayName => displayName;
        public Archetype Type => archetype;
        public float MaxDamage => maxDamage;
        public float DamagePercent => maxDamage > 0f ? Mathf.Clamp01(Damage.Value / maxDamage) : 0f;
        public bool IsFragile => fragile;
        /// <summary>True once delivered in a crane job (until the job restarts). Every peer.</summary>
        public bool IsPlaced => IsSpawned && Placed.Value;
        /// <summary>Where the load goes back to on a reset (host).</summary>
        public Vector3 CheckpointPosition => checkpointPosition;

        /// <summary>A crate: the Balanced Crate archetype, or "crate" in its name (whatever archetype it was given).</summary>
        public bool LooksLikeCrate =>
            archetype == Archetype.BalancedCrate ||
            name.IndexOf("crate", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
            (displayName != null && displayName.IndexOf("crate", System.StringComparison.OrdinalIgnoreCase) >= 0);
        /// <summary>True once the load has broken apart (until the challenge restarts).</summary>
        public bool IsBroken => IsSpawned && Destroyed.Value;
        public Rigidbody Body { get; private set; }

        /// <summary>Center used for delivery and camera framing (rendered position).</summary>
        public Vector3 VisualCenter => GetWorldBounds().center;

        /// <summary>Middle of the load's underside (where floor hazards touch it).</summary>
        public Vector3 BottomCenter
        {
            get
            {
                Bounds bounds = GetWorldBounds();
                return new Vector3(bounds.center.x, bounds.min.y, bounds.center.z);
            }
        }

        const float DamageFxMinAmount = 1.5f;   // smaller damage (hazards every physics step) is batched...
        const float DamageFxInterval = 0.25f;   // ...and sent at most this often

        Collider[] colliders;
        bool[] colliderStartEnabled;
        LoadDamageVisuals damageVisuals;
        float pendingFxAmount;
        Vector3 pendingFxPoint;
        float lastFxTime;
        NetworkTransform networkTransform;
        Vector3 startPosition;
        Quaternion startRotation;
        Vector3 checkpointPosition;
        Quaternion checkpointRotation;
        float damageGraceUntil;   // just teleported: no damage of any kind
        float impactGraceUntil;   // falling after a crane tip-over: no impact damage (the tip-over already cost some)
        float flashTimer;
        float lastFlashKey;
        float lastImpactFeedbackTime = -10f;
        Material[] flashMaterials;
        Color[] flashBaseColors;

        void Awake()
        {
            Body = GetComponent<Rigidbody>();
            networkTransform = GetComponent<NetworkTransform>();
            colliders = GetComponentsInChildren<Collider>();
            colliderStartEnabled = new bool[colliders.Length];
            for (int i = 0; i < colliders.Length; i++) colliderStartEnabled[i] = colliders[i].enabled;
            if (useCustomCenterOfMass) Body.centerOfMass = customCenterOfMass;

            damageVisuals = GetComponent<LoadDamageVisuals>();
            if (damageVisuals == null) damageVisuals = gameObject.AddComponent<LoadDamageVisuals>();

            // Scene pose = start pose. Stored in Awake so restarting a session never "remembers" a moved pose.
            startPosition = transform.position;
            startRotation = transform.rotation;
            checkpointPosition = startPosition;
            checkpointRotation = startRotation;

            if (flashRenderers == null || flashRenderers.Length == 0) flashRenderers = GetComponentsInChildren<Renderer>();
            var materials = new List<Material>();
            var baseColors = new List<Color>();
            foreach (Renderer r in flashRenderers)
            {
                if (r == null || r.GetComponent<RopeAttachPoint>() != null) continue; // sockets have their own colors
                Material m = r.material;
                materials.Add(m);
                baseColors.Add(m.HasProperty("_BaseColor") ? m.GetColor("_BaseColor") : (m.HasProperty("_Color") ? m.color : Color.white));
            }
            flashMaterials = materials.ToArray();
            flashBaseColors = baseColors.ToArray();
        }

        public override void OnNetworkSpawn()
        {
            All.Add(this);
            Damage.OnValueChanged += OnDamageChanged;
            Destroyed.OnValueChanged += OnDestroyedChanged;

            // A new session always starts with the load whole, even if a damage value was saved into the scene.
            if (IsServer)
            {
                if (Damage.Value != 0f) Damage.Value = 0f;
                if (Destroyed.Value) Destroyed.Value = false;
                if (Placed.Value) Placed.Value = false;
            }

            // Joining a session in progress: show the damage / break that already happened (without flying pieces).
            if (Destroyed.Value) ApplyBrokenState(true, false);
            else if (Damage.Value > 0f) damageVisuals.ApplyEarlierDamage(Damage.Value);
        }

        public override void OnNetworkDespawn()
        {
            All.Remove(this);
            Damage.OnValueChanged -= OnDamageChanged;
            Destroyed.OnValueChanged -= OnDestroyedChanged;
        }

        // ------------------------------------------------------------------ host: damage

        void OnCollisionEnter(Collision collision)
        {
            if (!IsSpawned || !IsServer || Time.time < damageGraceUntil || Destroyed.Value) return;
            if (ignorePlayerImpacts && collision.collider.GetComponentInParent<PlayerController>() != null) return;

            float speed;
            Vector3 point;
            if (collision.contactCount > 0)
            {
                ContactPoint contact = collision.GetContact(0);
                speed = Mathf.Abs(Vector3.Dot(collision.relativeVelocity, contact.normal));
                point = contact.point;
            }
            else
            {
                speed = collision.relativeVelocity.magnitude;
                point = transform.position;
            }

            // Protected things (the client's car, the fence) count any real touch, even during a tip-over.
            ProtectedObject protectedObject = collision.collider.GetComponentInParent<ProtectedObject>();
            if (protectedObject != null) protectedObject.ServerReportHit(this, collision.relativeVelocity.magnitude, point);

            if (Time.time < impactGraceUntil) return;
            if (speed > safeImpactSpeed)
            {
                ServerApplyDamage((speed - safeImpactSpeed) * damagePerImpactSpeed, point);
            }
        }

        public void ServerApplyDamage(float amount, Vector3 point)
        {
            if (!IsServer || amount <= 0f || Destroyed.Value || Time.time < damageGraceUntil) return;

            Damage.Value = Mathf.Min(maxDamage, Damage.Value + amount);

            // Hazards apply small damage every physics step; only play the impact cue now and then.
            ChallengeManager manager = ChallengeManager.Instance;
            if (manager != null && (amount >= 2f || Time.time - lastImpactFeedbackTime > 0.5f))
            {
                lastImpactFeedbackTime = Time.time;
                manager.ServerFeedback(fragile ? FeedbackType.GlassCrack : FeedbackType.Impact, point);
            }

            // Everyone sees the hit on the load itself (dents, cracked planks, splinters).
            pendingFxAmount += amount;
            pendingFxPoint = transform.InverseTransformPoint(point);
            if (pendingFxAmount >= DamageFxMinAmount) ServerFlushDamageFx();

            if (Damage.Value >= maxDamage && BreaksAtFullDamage) ServerBreak(point);
        }

        /// <summary>
        /// Breaks apart at 100% damage? Fragile loads always do. Others too, unless the running challenge says only
        /// fragile loads break (then a battered crate just costs points).
        /// </summary>
        public bool BreaksAtFullDamage
        {
            get
            {
                if (fragile) return true;
                ChallengeManager manager = ChallengeManager.Instance;
                Challenge challenge = manager != null ? manager.Current : null;
                return challenge == null || !challenge.OnlyFragileLoadsBreak;
            }
        }

        /// <summary>Host: no impact damage for a while (the load falls off a tipped-over crane).</summary>
        public void ServerSuppressImpactDamage(float seconds)
        {
            impactGraceUntil = Mathf.Max(impactGraceUntil, Time.time + seconds);
        }

        /// <summary>
        /// Host: delivered as one lift of a crane job. It stays exactly where it was set down (frozen) and can't be
        /// grabbed again; a restart frees it.
        /// </summary>
        public void ServerPlace()
        {
            if (!IsServer || Destroyed.Value) return;
            if (!Body.isKinematic)
            {
                Body.linearVelocity = Vector3.zero;
                Body.angularVelocity = Vector3.zero;
                Body.isKinematic = true;
            }
            Placed.Value = true;
        }

        void ServerFlushDamageFx()
        {
            if (pendingFxAmount <= 0f) return;
            DamageFxRpc(pendingFxPoint, pendingFxAmount);
            pendingFxAmount = 0f;
            lastFxTime = Time.time;
        }

        /// <summary>Max damage: the load bursts apart, its ropes drop, and the body stays frozen (hidden) until a restart.</summary>
        void ServerBreak(Vector3 point)
        {
            ServerFlushDamageFx();
            Vector3 velocity = Body.isKinematic ? Vector3.zero : Body.linearVelocity;
            BreakRpc(transform.InverseTransformPoint(point), velocity); // pieces fly with the load's motion
            Destroyed.Value = true;

            RopeSystem ropes = RopeSystem.Instance;
            if (ropes != null) ropes.ServerRemoveRopesOnLoad(this);

            if (!Body.isKinematic)
            {
                Body.linearVelocity = Vector3.zero;
                Body.angularVelocity = Vector3.zero;
                Body.isKinematic = true;
            }
        }

        [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
        void DamageFxRpc(Vector3 localPoint, float amount)
        {
            damageVisuals.ApplyHit(localPoint, amount);
            GameHUD.ShowLoadDamage(this, transform.TransformPoint(localPoint), amount); // "CRUNCH! -15%" where it was hit
        }

        [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
        void BreakRpc(Vector3 localPoint, Vector3 velocity)
        {
            damageVisuals.Break(localPoint, velocity, true);
            SetCollidersEnabled(false);
        }

        void OnDestroyedChanged(bool previous, bool current)
        {
            if (previous != current) ApplyBrokenState(current, true);
        }

        /// <summary>Every peer: a broken load has no colliders and shows only its pieces; a restored one is whole again.</summary>
        void ApplyBrokenState(bool broken, bool withPieces)
        {
            SetCollidersEnabled(!broken);
            if (broken) damageVisuals.Break(damageVisuals.LocalCenter, Vector3.zero, withPieces);
            else damageVisuals.Restore();
        }

        void SetCollidersEnabled(bool enabled)
        {
            for (int i = 0; i < colliders.Length; i++)
            {
                if (colliders[i] != null) colliders[i].enabled = enabled && colliderStartEnabled[i];
            }
        }

        // ------------------------------------------------------------------ host: checkpoints & resets

        public void ServerSetCheckpoint(Vector3 position, Quaternion rotation)
        {
            checkpointPosition = position;
            checkpointRotation = rotation;
        }

        /// <summary>Recovery (GDD 7): back to the last checkpoint, damage is kept.</summary>
        public void ServerResetToCheckpoint()
        {
            ServerTeleport(checkpointPosition, checkpointRotation);
        }

        /// <summary>Full reset for a (re)started challenge.</summary>
        public void ServerResetToStart()
        {
            checkpointPosition = startPosition;
            checkpointRotation = startRotation;
            pendingFxAmount = 0f;
            impactGraceUntil = 0f;
            Damage.Value = 0f;
            Destroyed.Value = false;
            Placed.Value = false;
            if (Body.isKinematic) Body.isKinematic = false; // frozen while it was broken or placed
            ServerTeleport(startPosition, startRotation);
        }

        void ServerTeleport(Vector3 position, Quaternion rotation)
        {
            if (!IsServer) return;
            Body.position = position;
            Body.rotation = rotation;
            Body.linearVelocity = Vector3.zero;
            Body.angularVelocity = Vector3.zero;
            transform.SetPositionAndRotation(position, rotation);
            if (networkTransform != null && networkTransform.CanCommitToTransform)
            {
                networkTransform.Teleport(position, rotation, transform.localScale);
            }
            damageGraceUntil = Time.time + 1f; // landing after a reset never counts as damage
        }

        // ------------------------------------------------------------------ shared helpers

        public Bounds GetWorldBounds()
        {
            bool hasBounds = false;
            var bounds = new Bounds(transform.position, Vector3.zero);
            foreach (Collider c in colliders)
            {
                if (c == null || c.isTrigger || !c.enabled) continue;
                if (!hasBounds)
                {
                    bounds = c.bounds;
                    hasBounds = true;
                }
                else
                {
                    bounds.Encapsulate(c.bounds);
                }
            }
            return bounds;
        }

        public float Speed => Body != null && !Body.isKinematic ? Body.linearVelocity.magnitude : 0f;

        // ------------------------------------------------------------------ every peer: wear + damage flash

        void OnDamageChanged(float previous, float current)
        {
            if (current > previous) flashTimer = 0.3f;
            else if (current < previous) damageVisuals.Restore(); // restarted: whole again
        }

        void Update()
        {
            if (IsServer && pendingFxAmount > 0f && Time.time - lastFxTime > DamageFxInterval) ServerFlushDamageFx();
            if (flashMaterials == null || flashMaterials.Length == 0) return;

            // The load's own mesh (hidden when it is rebuilt as a wooden crate) gets darker and scuffed as it is
            // damaged, with a short red flash on each hit.
            flashTimer = Mathf.Max(0f, flashTimer - Time.deltaTime);
            float flash = flashTimer / 0.3f;
            float wear = IsSpawned ? DamagePercent : 0f;
            float key = flash + wear * 7f;
            if (Mathf.Approximately(key, lastFlashKey)) return; // nothing changed since last frame
            lastFlashKey = key;

            for (int i = 0; i < flashMaterials.Length; i++)
            {
                Color baseColor = flashBaseColors[i];
                Color worn = new Color(baseColor.r * 0.45f, baseColor.g * 0.42f, baseColor.b * 0.4f, baseColor.a);
                Color color = Color.Lerp(baseColor, worn, wear);
                color = Color.Lerp(color, new Color(1f, 0.15f, 0.1f, baseColor.a), flash * 0.6f);
                VisualUtil.SetColor(flashMaterials[i], color);
            }
        }

        [ContextMenu("Apply Archetype Defaults")]
        void ApplyArchetypeDefaults()
        {
            var rb = GetComponent<Rigidbody>();
            switch (archetype)
            {
                case Archetype.BalancedCrate:
                    displayName = "Crate";
                    safeImpactSpeed = 4f; damagePerImpactSpeed = 6f; fragile = false;
                    if (rb != null) rb.mass = 120f;
                    break;
                case Archetype.LongBeam:
                    displayName = "Steel Beam";
                    safeImpactSpeed = 3.5f; damagePerImpactSpeed = 6f; fragile = false;
                    if (rb != null) rb.mass = 150f;
                    break;
                case Archetype.Fragile:
                    displayName = "Glass Statue";
                    safeImpactSpeed = 1.6f; damagePerImpactSpeed = 22f; fragile = true;
                    if (rb != null) rb.mass = 45f;
                    break;
            }
#if UNITY_EDITOR
            UnityEditor.EditorUtility.SetDirty(this);
            if (rb != null) UnityEditor.EditorUtility.SetDirty(rb);
#endif
        }

        void OnDrawGizmosSelected()
        {
            if (!useCustomCenterOfMass) return;
            Gizmos.color = Color.red;
            Gizmos.DrawSphere(transform.TransformPoint(customCenterOfMass), 0.12f);
        }
    }
}
