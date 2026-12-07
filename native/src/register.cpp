#include "display_modes.hpp"
#include "ps1_audio_sandbox.hpp"
#include "ps2_iop_audio_sandbox.hpp"
#include "ps2_graphics_layout.hpp"
#include "video_stream_str.hpp"
#include "audio_stream_xa.hpp"
#include <godot_cpp/core/class_db.hpp>
#include <godot_cpp/godot.hpp>
using namespace godot;
void initialize_spatial(ModuleInitializationLevel level){if(level==MODULE_INITIALIZATION_LEVEL_SCENE){GDREGISTER_CLASS(NativeDisplayModes);GDREGISTER_CLASS(NativePs1AudioSandbox);GDREGISTER_CLASS(NativePs2IopAudioSandbox);GDREGISTER_CLASS(NativePs2GraphicsLayout);GDREGISTER_CLASS(VideoStreamPlaybackSTR);GDREGISTER_CLASS(VideoStreamSTR);GDREGISTER_CLASS(AudioStreamPlaybackXA);GDREGISTER_CLASS(AudioStreamXA);}}
void uninitialize_spatial(ModuleInitializationLevel level){}
extern "C" GDExtensionBool GDE_EXPORT spatial_library_init(GDExtensionInterfaceGetProcAddress get_proc,GDExtensionClassLibraryPtr library,GDExtensionInitialization *initialization){
 GDExtensionBinding::InitObject init(get_proc,library,initialization);init.register_initializer(initialize_spatial);init.register_terminator(uninitialize_spatial);init.set_minimum_library_initialization_level(MODULE_INITIALIZATION_LEVEL_SCENE);return init.init();
}
