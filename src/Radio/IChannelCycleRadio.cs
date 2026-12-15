namespace BetterRadio
{
    /// <summary>
    /// Common view of a home stereo / portable radio channel cycle used by
    /// <see cref="RadioController"/> to resolve and advance registered stations.
    /// </summary>
    internal interface IChannelCycleRadio
    {
        string SelectedStationId { get; }
        bool SkipCustomStation();
        void CancelCustomToStandard();
    }
}
