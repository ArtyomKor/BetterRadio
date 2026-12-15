//! Small shared data structures for track metadata.

#[derive(Clone, Debug)]
#[allow(dead_code)]
pub struct TrackMeta {
    pub id: String,
    pub title: String,
    pub artist: String,
    pub duration_ms: u64,
}

#[derive(Clone, Debug)]
pub struct TrackInfo {
    pub id: String,
    pub title: String,
    pub artist: String,
    #[allow(dead_code)]
    pub url: String,
    #[allow(dead_code)]
    pub extension: &'static str,
}
