namespace BetterRadio.Api
{
    /// <summary>
    /// Base class for a station module implementation. Third-party mods create
    /// a station, register it through BetterRadioApi and provide audio through
    /// <see cref="StationContext.Audio"/>.
    /// </summary>
    public abstract class RadioStation
    {
        public abstract StationDescriptor Descriptor { get; }

        private StationContext _context;
        protected StationContext Context { get { return _context; } }

        internal StationAudio AudioForStatus
        {
            get { return _context != null ? _context.Audio : null; }
        }

        public virtual StationAvailability GetAvailability()
        {
            return StationAvailability.Available;
        }

        public abstract bool Start(StationContext context);

        public abstract void Stop();

        public virtual bool Skip()
        {
            return _context != null && _context.Audio.Skip();
        }

        public virtual void Tick() { }

        /// <summary>
        /// Called when the game is quitting. Stations should stop background
        /// network/listener threads here but must not block the shutdown.
        /// </summary>
        internal virtual void OnApplicationQuit() { }

        /// <summary>
        /// Optional station-specific UI shown in the shared in-game BetterRadio
        /// window (F8). The core already renders now-playing info, playback
        /// controls, queue/history for TrackListStation; override this to add
        /// charts, playlists, settings or other station controls.
        /// </summary>
        public virtual void BuildWindowUi(StationWindowPanel panel) { }

        /// <summary>
        /// True when <see cref="BuildWindowUi"/> draws its own scrollable area
        /// that needs extra vertical space below the common track list.
        /// </summary>
        public virtual bool HasCustomWindowContent { get { return false; } }

        /// <summary>
        /// True when the station appears as a tab in the shared in-game
        /// BetterRadio window (F8). Stations can override this to hide their
        /// tab while remaining tuned/playable on the radio.
        /// </summary>
        public virtual bool ShowInWindow { get { return true; } }

        /// <summary>
        /// Called once after the game world has loaded, before any radio is
        /// switched on. Stations can use it to resolve the first tracks and
        /// call <see cref="Http.Prefetch"/> so playback starts instantly.
        /// Implementations must not block the Unity main thread: do network
        /// work on a background thread and check availability/credentials
        /// inside the method.
        /// </summary>
        public virtual void WarmUp() { }

        internal void BindContext(StationContext context)
        {
            _context = context;
        }

        internal void UnbindContext()
        {
            _context = null;
        }
    }
}
