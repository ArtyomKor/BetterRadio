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
