// Exports the C shim in engine_vehicle2.cpp from libmagicphysx. Outside Windows rustc hides every symbol of a cdylib that
// Rust does not export, C++ visibility attributes included, so each ev_* function gets a #[no_mangle] forwarder, as
// csbindgen does for the magicphysx_* functions. Vultured's PhysXVehicleNative.cs binds these names.
use std::ffi::c_void;

macro_rules! export {
    ($($name:ident = $shim:ident($($arg:ident: $type:ty),*) $(-> $ret:ty)?;)*) => {
        extern "C" {
            $(fn $shim($($arg: $type),*) $(-> $ret)?;)*
        }
        $(
            #[no_mangle]
            pub unsafe extern "C" fn $name($($arg: $type),*) $(-> $ret)? {
                $shim($($arg),*)
            }
        )*
    };
}

export! {
    engine_vehicle_abi = ev_abi(sizes: *mut u32, count: u32) -> u32;
    engine_vehicle_create = ev_create(chassis: *mut c_void, wheel_count: u32, initial_gear: u32) -> *mut c_void;
    engine_vehicle_destroy = ev_destroy(vehicle: *mut c_void, release_native: u32);
    engine_vehicle_set_params = ev_set_params(vehicle: *mut c_void, params: *const c_void, wheels: *const c_void);
    engine_vehicle_set_frictions = ev_set_frictions(
        vehicle: *mut c_void, materials: *const *mut c_void, frictions: *const f32, count: u32, default_friction: f32);
    engine_vehicle_reset = ev_reset(vehicle: *mut c_void, gear_index: u32);
    engine_vehicle_step = ev_step(
        vehicle: *mut c_void, scene: *mut c_void, dt: f32, input: *const c_void, wheel_inputs: *const c_void,
        wheel_outputs: *mut c_void, output: *mut c_void);
}
