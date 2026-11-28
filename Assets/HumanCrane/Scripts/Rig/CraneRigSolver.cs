using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// Runs the crane rig's rope solve after the players have moved this physics step (CraneRig itself runs before
    /// them so riders follow the new beam pose). Added automatically by <see cref="CraneRig"/>.
    /// </summary>
    [DefaultExecutionOrder(90)] // after PlayerController (-50), before RopeSystem (100)
    [RequireComponent(typeof(CraneRig))]
    public class CraneRigSolver : MonoBehaviour
    {
        CraneRig rig;

        void Awake() => rig = GetComponent<CraneRig>();

        void FixedUpdate()
        {
            if (rig != null) rig.ServerSolve(Time.fixedDeltaTime);
        }
    }
}
