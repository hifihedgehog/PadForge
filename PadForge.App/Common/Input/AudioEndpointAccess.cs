namespace PadForge.Common.Input
{
    /// <summary>
    /// Whether this process may play sound on an audio endpoint of the PC or
    /// change one of its sound settings. PadForge plays in four places: a
    /// sound macro on the default output, rumble on a chosen endpoint, a
    /// controller's own speaker over USB, and another PC's sound on the
    /// default output while its screen is watched over Remote Play. While
    /// somebody listens over Remote Play it also holds a silent stream open on
    /// the default output. It changes a setting in five: the master volume and
    /// a program's volume in the mixer, both from a macro, an endpoint it
    /// switches on, the default output it puts back, and the mute of the PC
    /// while somebody watches it. Always yes in the app, where nothing sets
    /// the flag.
    ///
    /// <para>The test host says no for its whole life (AudioEndpointOffLimits
    /// in PadForge.Tests). A test hands a service a player of its own. A
    /// test, or a build of the code with one of its checks removed, that
    /// reaches a real endpoint plays nothing and changes nothing, so the
    /// bench stays as quiet and as loud as its owner left it. A capture that
    /// only listens is not asked about. An endpoint's mute, which a mic light
    /// can follow, is not read either (AudioMuteService).</para>
    /// </summary>
    internal static class AudioEndpointAccess
    {
        /// <summary>Set by the test assembly for the life of its process,
        /// never by the app. False in production, where every call is as it
        /// was.</summary>
        internal static bool OffLimitsForTest;

        /// <summary>True in the test host.</summary>
        internal static bool Refuses => OffLimitsForTest;
    }
}
