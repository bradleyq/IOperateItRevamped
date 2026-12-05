namespace DriveIt.Utils
{
    /// <summary>
    /// Single source of truth for every low-speed threshold (m/s). Three tiers plus the slip-ratio floor.
    /// Keep PARK < STOP < HOLD.
    /// </summary>
    internal static class LowSpeed
    {
        /// <summary>Standstill state: gear/auto-neutral logic, "stopped" detection (~0.56 mph).</summary>
        public const float PARK = 0.25f;

        /// <summary>
        /// Effectively stopped (~1.3 mph): standstill assist (velocity and yaw damping), lateral grip fully
        /// static, subclass braked lateral-velocity kill.
        /// </summary>
        public const float STOP = 0.6f;

        /// <summary>
        /// Low-speed handling range (~4.5 mph): brake static hold, ABS cutoff, slip-angle filter speed floor.
        /// ABS and the hold hand off at exactly this speed.
        /// </summary>
        public const float HOLD = 2.0f;

        /// <summary>Minimum reference speed in the slip-ratio denominator (shared by Wheel and tire/TCS/ABS code).</summary>
        public const float SLIP_FLOOR = 1.0f;
    }
}
