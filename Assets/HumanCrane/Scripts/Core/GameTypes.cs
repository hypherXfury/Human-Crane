namespace HumanCrane
{
    /// <summary>What kind of object a rope end can be attached to.</summary>
    public enum AttachPointKind : byte
    {
        LoadSocket,     // authored socket on a load (crate, beam, fragile object)
        Anchor,         // fixed world anchor (post, ring, bollard)
        Winch,          // fixed anchor that a player can operate to reel the rope in/out
        PlayerHarness   // the harness point on every player (rope "in hand")
    }

    /// <summary>Readable tension state of a rope (GDD 5.1).</summary>
    public enum RopeState : byte
    {
        Slack,
        Taut,
        Overloaded
    }

    public enum ChallengePhase : byte
    {
        Waiting,
        Running,
        Completed,
        Failed
    }

    public enum FailReason : byte
    {
        None,
        TimeUp,
        LoadDestroyed,
        Fired          // the crane tipped over too often (new GDD: 3 tip-overs and the crew is fired)
    }

    /// <summary>Server answer to a player's interaction request. Shown as a HUD toast on the requesting client.</summary>
    public enum InteractionResult : byte
    {
        None,
        RopeAttached,
        RopeTied,
        RopeTaken,
        RopeRouted,
        RopeUnrouted,
        RopeReleased,
        WinchStarted,
        WinchStopped,
        NoRopesLeft,
        TooFar,
        Occupied,
        SameObject,
        RopeTooShort,
        PulleyFull,
        NeedRopeForPulley,
        NothingToRelease
    }

    /// <summary>One-shot feedback events broadcast by the server (sound + HUD toast).</summary>
    public enum FeedbackType : byte
    {
        Attach,
        Detach,
        RopeSnap,
        Impact,
        Delivered,
        Failed,
        LoadReset,
        ChallengeStart,
        Ping,
        Checkpoint,
        PlayerRespawn,  // a player fell off the map and was put back (data = their PlayerIndex)
        LoadBroken,     // played locally when a load bursts apart
        // ---- the human crane (new GDD)
        TipOver,        // the crane went over (data = the job's tip-over count so far)
        LiftDelivered,  // one lift of a job is done (data = the index of the next lift)
        ProtectedHit,   // a load hit something protected, e.g. the client's car (data = the penalty)
        CrewSwapped,    // the crew swapped parts
        ClockStarted,   // the first worker climbed on: the job clock runs
        GlassCrack,     // a fragile load took a hit
        GlassBroken     // played locally when a glass load shatters
    }
}
