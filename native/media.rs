//! Thin Windows ABI for MicRelay's 10 ms uplink. The playout queue is the
//! unmodified WrenAudio v0.1.2 module (MIT, see licenses/WrenAudio-MIT.txt).
#[allow(dead_code)]
mod jitter {
    include!("wren/jitter.rs");

    impl<T> AdaptiveJitterBuffer<T> {
        // A reliable burst boundary proves there is no more data coming.
        // Do not strand a short word below the usual startup threshold.
        pub fn finish_burst(&mut self) {
            if self.len>0 { self.playing=true; }
            self.reset_timing();
        }
    }
}

use jitter::{AdaptiveJitterBuffer, PopOutcome};
use std::{ffi::c_void, ptr, mem::size_of};
type Block = [u8;320];
type Handle = *mut c_void;

// Windows CNG owns the implementation of AES-GCM. A new key is delivered
// inside the authenticated TLS stream at each microphone start.
#[repr(C)]
struct AuthInfo {
    size: u32, version: u32, nonce:*const u8, nonce_len:u32,
    aad:*const u8, aad_len:u32, tag:*const u8, tag_len:u32,
    mac:*mut u8, mac_len:u32, aad_total:u32, data_total:u64, flags:u32,
}
#[link(name="bcrypt")]
extern "system" {
    fn BCryptOpenAlgorithmProvider(out:*mut Handle, id:*const u16, provider:*const u16, flags:u32)->i32;
    fn BCryptSetProperty(handle:Handle, name:*const u16, value:*const u16, size:u32, flags:u32)->i32;
    fn BCryptGenerateSymmetricKey(alg:Handle, key:*mut Handle, object:*mut u8, len:u32, secret:*const u8, size:u32, flags:u32)->i32;
    fn BCryptDecrypt(key:Handle, src:*const u8, len:u32, info:*mut AuthInfo, iv:*mut u8, iv_len:u32, dst:*mut u8, capacity:u32, written:*mut u32, flags:u32)->i32;
    fn BCryptDestroyKey(key:Handle)->i32;
    fn BCryptCloseAlgorithmProvider(alg:Handle,flags:u32)->i32;
}

pub struct Route {
    alg:Handle, key:Handle, generation:u32, queue:AdaptiveJitterBuffer<Block>,
    tail:i16, loss:u32, highest:Option<u32>, seen:u64,
}
impl Drop for Route {
    fn drop(&mut self) {
        unsafe {
            if !self.key.is_null() { BCryptDestroyKey(self.key); }
            if !self.alg.is_null() { BCryptCloseAlgorithmProvider(self.alg,0); }
        }
    }
}
fn wide(s:&str)->Vec<u16> {s.encode_utf16().chain([0]).collect()}

#[no_mangle]
pub unsafe extern "C" fn media_open(generation:u32,secret:&[u8;32])->*mut Route {
    let mut r=Box::new(Route{
        alg:ptr::null_mut(), key:ptr::null_mut(), generation,
        queue:AdaptiveJitterBuffer::new(10,15,80), tail:0,loss:0,highest:None,seen:0
    });
    let mode=wide("ChainingModeGCM");
    if BCryptOpenAlgorithmProvider(&mut r.alg,wide("AES").as_ptr(),ptr::null(),0)!=0 ||
       BCryptSetProperty(r.alg,wide("ChainingMode").as_ptr(),mode.as_ptr(),2*mode.len() as u32,0)!=0 ||
       BCryptGenerateSymmetricKey(r.alg,&mut r.key,ptr::null_mut(),0,secret.as_ptr(),32,0)!=0 {
        return ptr::null_mut();
    }
    Box::into_raw(r)
}
#[no_mangle]
pub unsafe extern "C" fn media_close(route:*mut Route) {
    if !route.is_null(){drop(Box::from_raw(route));}
}
impl Route {
    fn accept(&mut self,seq:u32,ms:u64,frame:Block)->i32 {
        // TLS mirrors and authenticated UDP share a replay window.
        match self.highest {
            Some(high) if seq<=high => {
                let age=high-seq;
                if age>=64 || self.seen & (1<<age)!=0 {return 0;}
                self.seen|=1<<age;
            }
            high=>{
                self.seen=self.seen.checked_shl(seq-high.unwrap_or(seq)).unwrap_or(0)|1;
                self.highest=Some(seq);
            }
        }
        self.queue.push(seq,ms,frame) as i32
    }
}
#[no_mangle]
pub unsafe extern "C" fn media_udp(r:&mut Route, packet:&[u8;348], ms:u64)->i32 {
    if packet[0..4]!=r.generation.to_be_bytes(){return -1;}
    let mut out=[0u8;320];
    let mut info=AuthInfo{
        size:size_of::<AuthInfo>() as u32,version:1,nonce:packet.as_ptr(),nonce_len:12,
        aad:packet.as_ptr(),aad_len:12,tag:packet[332..].as_ptr(),tag_len:16,mac:ptr::null_mut(),
        mac_len:0,aad_total:0,data_total:0,flags:0
    };
    let mut count=0;
    if BCryptDecrypt(r.key,packet[12..].as_ptr(),320,&mut info,ptr::null_mut(),0,
        out.as_mut_ptr(),320,&mut count,0)!=0 || count!=320 {return -1;}
    r.accept(u32::from_be_bytes(packet[4..8].try_into().unwrap()),ms,out)
}
#[no_mangle]
pub extern "C" fn media_tcp(r:&mut Route,seq:u32,frame:&Block,ms:u64)->i32 {
    r.accept(seq,ms,*frame)
}
#[no_mangle]
pub extern "C" fn media_quiet(r:&mut Route){
    r.queue.finish_burst();
}
#[no_mangle]
pub extern "C" fn media_pop(r:&mut Route,out:&mut Block,stats:&mut [u32;3])->i32 {
    let result=match r.queue.pop(){
        PopOutcome::Frame(frame)=>{
            *out=frame;
            r.tail=i16::from_le_bytes([frame[318],frame[319]]);
            r.loss=0;1
        }
        PopOutcome::MissingForPlc=>{
            // Adapted from WrenAudio RawPcm::decode_plc, shortened for speech.
            for (i,s) in out.chunks_exact_mut(2).enumerate(){
                let x=(r.loss*160+i as u32).min(319) as f32/319.0;
                let scale=0.5*(1.0+(std::f32::consts::PI*x).cos());
                s.copy_from_slice(&((r.tail as f32*scale).round() as i16).to_le_bytes());
            }
            r.loss=(r.loss+1).min(2);2
        }
        PopOutcome::Underrun=>0
    };
    let drops=if result==0 {0} else {r.queue.trim_excess(8)};
    *stats=[r.queue.target_depth_ms(),r.queue.buffered_ms(),drops as u32];
    result
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn short_onset_and_udp_mirrors() {
        unsafe {
            let handle=media_open(1,&[42;32]);
            assert!(!handle.is_null());
            let mut block=[0;320];
            let mut stats=[0;3];
            let route=&mut *handle;
            assert_eq!(media_tcp(route,0,&[1;320],0),1);
            assert_eq!(media_tcp(route,0,&[4;320],1),0);
            assert_eq!(media_pop(route,&mut block,&mut stats),0);
            media_quiet(route);
            assert_eq!(media_pop(route,&mut block,&mut stats),1);
            assert_eq!(block,[1;320]);
            assert_eq!(media_pop(route,&mut block,&mut stats),0);
            // Out-of-order after quiet, followed by a gap and an old duplicate.
            for i in [1,3,2,5] {
                assert_eq!(media_tcp(route,i,&[i as u8;320],500+i as u64),1);
            }
            media_quiet(route);
            for expected in [1,2,3,4,5] {
                let kind=media_pop(route,&mut block,&mut stats);
                if expected==4 { assert_eq!(kind,2); }
                else { assert_eq!(kind,1);assert_eq!(block,[expected;320]); }
            }
            assert_eq!(media_tcp(route,0,&[1;320],1000),0);
            assert_eq!(media_pop(route,&mut block,&mut stats),0);
            media_close(handle);
        }
    }
}
