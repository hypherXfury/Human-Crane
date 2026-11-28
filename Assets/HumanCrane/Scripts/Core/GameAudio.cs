using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// Loudness of the game sounds (ropes, winding, impacts, jingles) relative to voice chat.
    ///  - <see cref="Volume"/>: the "Game sounds" slider in the Esc menu, saved on this PC.
    ///  - Ducking: game sounds dip automatically while a teammate is talking, so voices stay clear.
    /// Every game sound multiplies its own volume by <see cref="Level"/>. Voice chat is not affected.
    /// </summary>
    public static class GameAudio
    {
        public const float DefaultVolume = 0.6f;
        const string VolumeKey = "HumanCrane.Audio.GameVolume";
        const float DuckedLevel = 0.55f; // game sounds drop to 55% while someone talks
        const float DuckDownSpeed = 5f;  // per second (fast, so the first word is already clear)
        const float DuckUpSpeed = 1.2f;  // per second (slow, so the sounds don't pump between words)

        static float volume = -1f;
        static float duck = 1f;

        public static float Volume
        {
            get
            {
                if (volume < 0f) volume = Mathf.Clamp01(PlayerPrefs.GetFloat(VolumeKey, DefaultVolume));
                return volume;
            }
            set
            {
                volume = Mathf.Clamp01(value);
                PlayerPrefs.SetFloat(VolumeKey, volume);
            }
        }

        /// <summary>Multiplier for every game sound right now (slider x ducking).</summary>
        public static float Level => Volume * duck;

        /// <summary>Called every frame by <see cref="VoiceChat"/>.</summary>
        public static void UpdateDucking(bool voiceActive, float dt)
        {
            duck = Mathf.MoveTowards(duck, voiceActive ? DuckedLevel : 1f, (voiceActive ? DuckDownSpeed : DuckUpSpeed) * dt);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            volume = -1f;
            duck = 1f;
        }
    }
}
