//! Common C FFI helpers: UTF-8 string conversion, allocation and version export.

use std::ffi::{CStr, CString};
use std::os::raw::c_char;
use std::ptr;

pub fn c_str_to_string(ptr: *const c_char) -> Option<String> {
    if ptr.is_null() {
        return None;
    }
    let cstr = unsafe { CStr::from_ptr(ptr) };
    cstr.to_str().ok().map(|s| s.to_owned())
}

pub fn to_c_string(s: String) -> *mut c_char {
    match CString::new(s) {
        Ok(c) => c.into_raw(),
        Err(_) => ptr::null_mut(),
    }
}

#[unsafe(no_mangle)]
pub extern "C" fn free_rust_string(s: *mut c_char) {
    if s.is_null() {
        return;
    }
    unsafe {
        let _ = CString::from_raw(s);
    }
}

#[unsafe(no_mangle)]
pub extern "C" fn radio_core_version() -> *mut c_char {
    to_c_string(env!("CARGO_PKG_VERSION").to_string())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn converts_strings_roundtrip() {
        let ptr = to_c_string("Привет 🎵".to_string());
        assert!(!ptr.is_null());
        let back = c_str_to_string(ptr);
        assert_eq!(back.as_deref(), Some("Привет 🎵"));
        free_rust_string(ptr);
    }

    #[test]
    fn handles_null_and_empty_pointers() {
        assert!(c_str_to_string(ptr::null()).is_none());
        let empty = to_c_string(String::new());
        assert_eq!(c_str_to_string(empty).as_deref(), Some(""));
        free_rust_string(empty);
        free_rust_string(ptr::null_mut());
    }

    #[test]
    fn reports_version() {
        let ptr = radio_core_version();
        let version = c_str_to_string(ptr).unwrap();
        assert_eq!(version, env!("CARGO_PKG_VERSION"));
        free_rust_string(ptr);
    }
}
