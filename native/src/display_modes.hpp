#pragma once
#include <godot_cpp/classes/ref_counted.hpp>
#include <godot_cpp/variant/dictionary.hpp>
#include <godot_cpp/variant/vector2i.hpp>
using namespace godot;
class NativeDisplayModes : public RefCounted {
 GDCLASS(NativeDisplayModes,RefCounted)
protected:
 static void _bind_methods();
public:
 static Dictionary supported_resolutions(const String &driver,const Vector2i &position,const Vector2i &current_size);
};
