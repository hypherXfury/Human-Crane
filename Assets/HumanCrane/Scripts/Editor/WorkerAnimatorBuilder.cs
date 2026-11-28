using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace HumanCrane.EditorTools
{
    /// <summary>
    /// Human Crane → Character → Build Worker Animator Controllers.
    /// Builds Assets/HumanCrane/Animation/WorkerMale.controller and WorkerFemale.controller from the Kevin Iglesias
    /// "Human Basic Motions" clips, for <see cref="WorkerAnimator"/>:
    /// - Base layer (IK on): Locomotion = 2D freeform blend of Idle01 + Walk01 and Run01 in 8 directions (in-place
    ///   clips, placed at the real speeds measured from their root-motion twins), Jump Up / Fall / Land, and Hang
    ///   (the Fall01 clip, from any state while the "Hanging" bool is on: the crane rig's Hook dangling from the rope).
    /// - "Hands" layer (Human Hands Mask): the ObjectGripHands01 pose, weight driven by WorkerAnimator.
    /// Running it again rebuilds the controllers in place, so Animators that use them stay linked.
    /// Only these two assets are written; scenes, prefabs and the Kevin Iglesias files are not touched.
    /// </summary>
    public static class WorkerAnimatorBuilder
    {
        const string OutputParent = "Assets/HumanCrane";
        const string OutputFolder = "Assets/HumanCrane/Animation";

        static readonly string[] Directions =
            { "Forward", "ForwardRight", "Right", "BackwardRight", "Backward", "BackwardLeft", "Left", "ForwardLeft" };

        static readonly Vector2[] DirectionVectors =
        {
            new Vector2(0f, 1f), new Vector2(0.7071f, 0.7071f), new Vector2(1f, 0f), new Vector2(0.7071f, -0.7071f),
            new Vector2(0f, -1f), new Vector2(-0.7071f, -0.7071f), new Vector2(-1f, 0f), new Vector2(-0.7071f, 0.7071f),
        };

        [MenuItem("Human Crane/Character/Build Worker Animator Controllers", priority = 20)]
        static void BuildAll()
        {
            Dictionary<string, string> models = IndexModelFiles();
            var report = new List<string>();
            bool male = Build("WorkerMale", "HumanM", models, report);
            bool female = Build("WorkerFemale", "HumanF", models, report);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            string summary = string.Join("\n", report);
            Debug.Log("[WorkerAnimatorBuilder]\n" + summary);
            EditorUtility.DisplayDialog("Human Crane",
                (male || female ? "Built in " + OutputFolder + ":\n\n" : "Nothing was built:\n\n") + summary, "OK");
        }

        // ------------------------------------------------------------------ finding the clips

        /// <summary>Every .fbx in the project by file name (Kevin Iglesias copies win if a name exists twice).</summary>
        static Dictionary<string, string> IndexModelFiles()
        {
            var result = new Dictionary<string, string>();
            foreach (string file in Directory.GetFiles(Application.dataPath, "*.fbx", SearchOption.AllDirectories))
            {
                string assetPath = "Assets" + file.Substring(Application.dataPath.Length).Replace('\\', '/');
                string name = Path.GetFileNameWithoutExtension(file);
                if (!result.ContainsKey(name) || assetPath.Contains("Kevin Iglesias")) result[name] = assetPath;
            }
            return result;
        }

        static AnimationClip LoadClip(Dictionary<string, string> models, string fileName)
        {
            if (!models.TryGetValue(fileName, out string path)) return null;
            foreach (Object asset in AssetDatabase.LoadAllAssetsAtPath(path))
            {
                if (asset is AnimationClip clip && !clip.name.StartsWith("__preview__")) return clip;
            }
            return null;
        }

        static AvatarMask FindMask(string fileName)
        {
            foreach (string guid in AssetDatabase.FindAssets("t:AvatarMask"))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (Path.GetFileNameWithoutExtension(path) == fileName) return AssetDatabase.LoadAssetAtPath<AvatarMask>(path);
            }
            return null;
        }

        /// <summary>Blend positions = the clips' real velocity (m/s), measured from the root-motion versions.</summary>
        static Vector2[] MeasurePositions(AnimationClip[] rootMotionClips, float fallbackSpeed)
        {
            var positions = new Vector2[Directions.Length];
            for (int i = 0; i < Directions.Length; i++)
            {
                Vector3 average = rootMotionClips[i] != null ? rootMotionClips[i].averageSpeed : Vector3.zero;
                var position = new Vector2(average.x, average.z);
                if (position.magnitude < 0.2f || Vector2.Dot(position.normalized, DirectionVectors[i]) < 0.5f)
                {
                    position = DirectionVectors[i] * fallbackSpeed;
                }
                positions[i] = position;
            }
            return positions;
        }

        // ------------------------------------------------------------------ building

        static bool Build(string controllerName, string prefix, Dictionary<string, string> models, List<string> report)
        {
            AnimationClip idle = LoadClip(models, prefix + "@Idle01");
            var walk = new AnimationClip[Directions.Length];
            var walkRootMotion = new AnimationClip[Directions.Length];
            var run = new AnimationClip[Directions.Length];
            var runRootMotion = new AnimationClip[Directions.Length];
            for (int i = 0; i < Directions.Length; i++)
            {
                walk[i] = LoadClip(models, $"{prefix}@Walk01_{Directions[i]}");
                walkRootMotion[i] = LoadClip(models, $"{prefix}@Walk01_{Directions[i]} [RM]");
                run[i] = LoadClip(models, $"{prefix}@Run01_{Directions[i]}");
                runRootMotion[i] = LoadClip(models, $"{prefix}@Run01_{Directions[i]} [RM]");
            }
            AnimationClip jumpUp = LoadClip(models, prefix + "@Jump01 - Begin");
            AnimationClip fall = LoadClip(models, prefix + "@Fall01");
            AnimationClip land = LoadClip(models, prefix + "@Jump01 - Land");
            AnimationClip grip = LoadClip(models, "Human@ObjectGripHands01");
            AvatarMask handsMask = FindMask("Human Hands Mask");

            if (idle == null || walk[0] == null || run[0] == null)
            {
                report.Add($"{controllerName}: skipped, the {prefix} Idle01 / Walk01 / Run01 clips weren't found " +
                           "(is the Kevin Iglesias \"Human Animations\" folder in Assets?).");
                return false;
            }

            Vector2[] walkPositions = MeasurePositions(walkRootMotion, 1.5f);
            Vector2[] runPositions = MeasurePositions(runRootMotion, 3.8f);
            float walkSpeed = walkPositions[0].magnitude;
            float runSpeed = Mathf.Max(runPositions[0].magnitude, walkSpeed + 0.5f);

            AnimatorController controller = CreateOrReset($"{OutputFolder}/{controllerName}.controller");
            AddFloat(controller, "MoveX", 0f);
            AddFloat(controller, "MoveZ", 0f);
            AddFloat(controller, "LocomotionSpeed", 1f);
            AddFloat(controller, "VerticalSpeed", 0f);
            controller.AddParameter(new AnimatorControllerParameter { name = "Grounded", type = AnimatorControllerParameterType.Bool, defaultBool = true });
            controller.AddParameter(new AnimatorControllerParameter { name = "Hanging", type = AnimatorControllerParameterType.Bool, defaultBool = false });
            // Read by WorkerAnimator to keep the feet from sliding.
            AddFloat(controller, "WalkClipSpeed", walkSpeed);
            AddFloat(controller, "RunClipSpeed", runSpeed);

            // ---- base layer
            AnimatorStateMachine machine = controller.layers[0].stateMachine;
            AnimatorState locomotion = controller.CreateBlendTreeInController("Locomotion", out BlendTree tree, 0);
            tree.blendType = BlendTreeType.FreeformDirectional2D;
            tree.blendParameter = "MoveX";
            tree.blendParameterY = "MoveZ";
            tree.AddChild(idle, Vector2.zero);
            for (int i = 0; i < Directions.Length; i++)
            {
                if (walk[i] != null) tree.AddChild(walk[i], walkPositions[i]);
                if (run[i] != null) tree.AddChild(run[i], runPositions[i]);
            }
            locomotion.speedParameterActive = true;
            locomotion.speedParameter = "LocomotionSpeed";
            machine.defaultState = locomotion;
            SetPosition(machine, locomotion, new Vector3(300f, 120f));

            AnimatorState jumpState = AddState(machine, "Jump Up", jumpUp, new Vector3(560f, 0f));
            AnimatorState fallState = AddState(machine, "Fall", fall, new Vector3(560f, 120f));
            AnimatorState landState = AddState(machine, "Land", land, new Vector3(560f, 240f));

            if (fallState != null)
            {
                AnimatorState afterFall = landState != null ? landState : locomotion;
                if (jumpState != null)
                {
                    Transition(locomotion, jumpState, 0.1f, -1f, Condition.NotGrounded, Condition.Rising);
                    Transition(jumpState, fallState, 0.15f, 0.85f);
                    Transition(jumpState, afterFall, 0.08f, -1f, Condition.Grounded, Condition.NotRising);
                }
                // Walking off a ledge (small steps don't count).
                Transition(locomotion, fallState, 0.2f, -1f, Condition.NotGrounded, Condition.Falling);
                Transition(fallState, afterFall, 0.08f, -1f, Condition.Grounded);
                if (landState != null) Transition(landState, locomotion, 0.2f, 0.45f);
            }

            // Crane rig: hanging from the rope (legs dangling) for as long as "Hanging" is on.
            AnimatorState hangState = AddState(machine, "Hang", fall, new Vector3(820f, 120f));
            if (hangState != null)
            {
                AnimatorStateTransition toHang = machine.AddAnyStateTransition(hangState);
                toHang.duration = 0.25f;
                toHang.hasExitTime = false;
                toHang.hasFixedDuration = true;
                toHang.canTransitionToSelf = false;
                toHang.AddCondition(AnimatorConditionMode.If, 0f, "Hanging");
                AnimatorStateTransition fromHang = hangState.AddTransition(locomotion);
                fromHang.duration = 0.25f;
                fromHang.hasExitTime = false;
                fromHang.hasFixedDuration = true;
                fromHang.AddCondition(AnimatorConditionMode.IfNot, 0f, "Hanging");
            }

            AnimatorControllerLayer[] layers = controller.layers;
            layers[0].iKPass = true; // WorkerAnimator.OnAnimatorIK (rope grip, lean, crouch)
            controller.layers = layers;

            // ---- hands layer: closed grip around the rope / crank / walkie-talkie
            if (grip != null && handsMask != null)
            {
                controller.AddLayer("Hands");
                layers = controller.layers;
                int hands = layers.Length - 1;
                layers[hands].avatarMask = handsMask;
                layers[hands].defaultWeight = 0f;
                layers[hands].blendingMode = AnimatorLayerBlendingMode.Override;
                controller.layers = layers;
                AnimatorState gripState = controller.layers[hands].stateMachine.AddState("Grip");
                gripState.motion = grip;
            }

            EditorUtility.SetDirty(controller);
            report.Add($"{controllerName}: walk {walkSpeed:0.00} m/s, run {runSpeed:0.00} m/s" +
                       (jumpState != null && fallState != null && landState != null ? ", jump/fall/land" : ", no jump clips") +
                       (hangState != null ? ", hang" : "") +
                       (grip != null && handsMask != null ? ", hand grip layer." : ", no hand grip layer (clip or mask missing)."));
            return true;
        }

        enum Condition { Grounded, NotGrounded, Rising, NotRising, Falling }

        static void Transition(AnimatorState from, AnimatorState to, float duration, float exitTime, params Condition[] conditions)
        {
            AnimatorStateTransition transition = from.AddTransition(to);
            transition.duration = duration;
            transition.hasExitTime = exitTime >= 0f;
            if (exitTime >= 0f) transition.exitTime = exitTime;
            transition.hasFixedDuration = true;
            foreach (Condition condition in conditions)
            {
                switch (condition)
                {
                    case Condition.Grounded: transition.AddCondition(AnimatorConditionMode.If, 0f, "Grounded"); break;
                    case Condition.NotGrounded: transition.AddCondition(AnimatorConditionMode.IfNot, 0f, "Grounded"); break;
                    case Condition.Rising: transition.AddCondition(AnimatorConditionMode.Greater, 1f, "VerticalSpeed"); break;
                    case Condition.NotRising: transition.AddCondition(AnimatorConditionMode.Less, 0.5f, "VerticalSpeed"); break;
                    case Condition.Falling: transition.AddCondition(AnimatorConditionMode.Less, -2.5f, "VerticalSpeed"); break;
                }
            }
        }

        static AnimatorState AddState(AnimatorStateMachine machine, string name, Motion motion, Vector3 position)
        {
            if (motion == null) return null;
            AnimatorState state = machine.AddState(name, position);
            state.motion = motion;
            return state;
        }

        static void SetPosition(AnimatorStateMachine machine, AnimatorState state, Vector3 position)
        {
            ChildAnimatorState[] states = machine.states;
            for (int i = 0; i < states.Length; i++)
            {
                if (states[i].state == state) states[i].position = position;
            }
            machine.states = states;
        }

        static void AddFloat(AnimatorController controller, string name, float value)
        {
            controller.AddParameter(new AnimatorControllerParameter { name = name, type = AnimatorControllerParameterType.Float, defaultFloat = value });
        }

        /// <summary>A new controller, or the existing one emptied (same asset, so references to it survive).</summary>
        static AnimatorController CreateOrReset(string path)
        {
            if (!AssetDatabase.IsValidFolder(OutputFolder)) AssetDatabase.CreateFolder(OutputParent, "Animation");

            var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
            if (controller == null) return AnimatorController.CreateAnimatorControllerAtPath(path);

            while (controller.layers.Length > 1) controller.RemoveLayer(controller.layers.Length - 1);
            AnimatorStateMachine machine = controller.layers[0].stateMachine;
            foreach (ChildAnimatorState child in machine.states) machine.RemoveState(child.state);
            foreach (ChildAnimatorStateMachine child in machine.stateMachines) machine.RemoveStateMachine(child.stateMachine);
            foreach (AnimatorStateTransition transition in machine.anyStateTransitions) machine.RemoveAnyStateTransition(transition);
            foreach (AnimatorTransition transition in machine.entryTransitions) machine.RemoveEntryTransition(transition);
            while (controller.parameters.Length > 0) controller.RemoveParameter(0);
            foreach (Object asset in AssetDatabase.LoadAllAssetsAtPath(path))
            {
                if (asset is BlendTree) Object.DestroyImmediate(asset, true); // left over from the old Locomotion state
            }
            return controller;
        }
    }
}
