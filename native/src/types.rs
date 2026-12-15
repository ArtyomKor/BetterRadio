//! Small shared data structures for track metadata.

#[derive(Clone, Debug)]
pub struct TrackMeta {
    pub id: String,
    pub title: String,
    pub artist: String,
}

#[derive(Clone, Debug)]
pub struct TrackInfo {
    pub id: String,
    pub title: String,
    pub artist: String,
    pub url: String,
    pub extension: &'static str,
}
