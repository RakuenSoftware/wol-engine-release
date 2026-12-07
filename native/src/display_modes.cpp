#include "display_modes.hpp"
#include <godot_cpp/core/class_db.hpp>
#include <godot_cpp/classes/file_access.hpp>
#include <godot_cpp/variant/packed_string_array.hpp>
#include <set>
#include <vector>
#include <memory>
#include <string>
#include <algorithm>
#if defined(_WIN32)
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#elif defined(WOL_APPLE_DISPLAY_MODES)
#include <CoreGraphics/CoreGraphics.h>
#elif defined(WOL_LINUX_DISPLAY_MODES)
#include <X11/Xlib.h>
#include <X11/extensions/Xrandr.h>
#include <wayland-client.h>
#include <filesystem>
#include <cstring>
#endif

void NativeDisplayModes::_bind_methods(){
 ClassDB::bind_static_method("NativeDisplayModes",D_METHOD("supported_resolutions","driver","position","current_size"),&NativeDisplayModes::supported_resolutions);
}
Dictionary NativeDisplayModes::supported_resolutions(const String &driver,const Vector2i &position,const Vector2i &current_size){
 std::set<std::pair<int,int>> sizes;
 bool enumerated=false;
#if defined(_WIN32)
 struct Selection { Vector2i origin;MONITORINFOEXW monitor{};bool found=false; } selection;
 selection.origin=position;
 EnumDisplayMonitors(nullptr,nullptr,[](HMONITOR monitor,HDC,LPRECT,LPARAM value)->BOOL{
  auto *selected=reinterpret_cast<Selection*>(value);
  MONITORINFOEXW info{};info.cbSize=sizeof(info);
  if(GetMonitorInfoW(monitor,reinterpret_cast<MONITORINFO*>(&info))&&info.rcMonitor.left==selected->origin.x&&info.rcMonitor.top==selected->origin.y){selected->monitor=info;selected->found=true;return FALSE;}
  return TRUE;
 },reinterpret_cast<LPARAM>(&selection));
 if(selection.found){
  DEVMODEW mode{};mode.dmSize=sizeof(mode);
  for(DWORD index=0;EnumDisplaySettingsW(selection.monitor.szDevice,index,&mode);index++){
   if(mode.dmPelsWidth>0&&mode.dmPelsHeight>0&&mode.dmBitsPerPel>=24)sizes.emplace(mode.dmPelsWidth,mode.dmPelsHeight);
  }
  enumerated=!sizes.empty();
 }
#elif defined(WOL_APPLE_DISPLAY_MODES)
 uint32_t count=0;
 if(CGGetActiveDisplayList(0,nullptr,&count)==kCGErrorSuccess){
  std::vector<CGDirectDisplayID> displays(count);
  if(CGGetActiveDisplayList(count,displays.data(),&count)==kCGErrorSuccess)for(auto display:displays){
   const CGRect bounds=CGDisplayBounds(display);
   if(count!=1&&(int(bounds.origin.x)!=position.x||int(bounds.origin.y)!=position.y))continue;
   CFArrayRef modes=CGDisplayCopyAllDisplayModes(display,nullptr);
   if(modes){
    for(CFIndex index=0;index<CFArrayGetCount(modes);index++){
     auto mode=static_cast<CGDisplayModeRef>(const_cast<void*>(CFArrayGetValueAtIndex(modes,index)));
     sizes.emplace(int(CGDisplayModeGetPixelWidth(mode)),int(CGDisplayModeGetPixelHeight(mode)));
    }
    CFRelease(modes);
   }
   enumerated=!sizes.empty();break;
  }
 }
#elif defined(WOL_LINUX_DISPLAY_MODES)
 if(driver.to_lower()=="wayland"){
  struct Output { wl_output *proxy=nullptr;int x=0,y=0,width=0,height=0,transform=0;std::string name;std::set<std::pair<int,int>> modes; };
  struct Collection { std::vector<std::unique_ptr<Output>> outputs; } collection;
  static const wl_output_listener listener={
   [](void *data,wl_output*,int32_t x,int32_t y,int32_t,int32_t,int32_t,const char*,const char*,int32_t transform){auto &o=*static_cast<Output*>(data);o.x=x;o.y=y;o.transform=transform;},
   [](void *data,wl_output*,uint32_t flags,int32_t width,int32_t height,int32_t){auto &o=*static_cast<Output*>(data);if(width>0&&height>0)o.modes.emplace(width,height);if(flags&WL_OUTPUT_MODE_CURRENT){o.width=width;o.height=height;}},
   [](void*,wl_output*){},[](void*,wl_output*,int32_t){},
   [](void *data,wl_output*,const char *name){static_cast<Output*>(data)->name=name;},
   [](void*,wl_output*,const char*){}
  };
  static const wl_registry_listener registry_listener={
   [](void *data,wl_registry *registry,uint32_t name,const char *interface,uint32_t version){
    if(std::strcmp(interface,wl_output_interface.name))return;
    auto &outputs=static_cast<Collection*>(data)->outputs;
    auto output=std::make_unique<Output>();
    output->proxy=static_cast<wl_output*>(wl_registry_bind(registry,name,&wl_output_interface,std::min(version,4u)));
    wl_output_add_listener(output->proxy,&listener,output.get());outputs.push_back(std::move(output));
   },[](void*,wl_registry*,uint32_t){}
  };
  // This independent connection never consumes the engine's Wayland events.
  if(wl_display *display=wl_display_connect(nullptr)){
   wl_registry *registry=wl_display_get_registry(display);
   wl_registry_add_listener(registry,&registry_listener,&collection);
   if(wl_display_roundtrip(display)>=0&&wl_display_roundtrip(display)>=0){
    Output *selected=nullptr;int matches=0;
    for(auto &output:collection.outputs){
     const bool rotated=(output->transform%2)!=0;
     const int width=rotated?output->height:output->width,height=rotated?output->width:output->height;
     if(collection.outputs.size()==1||(output->x==position.x&&output->y==position.y&&width==current_size.x&&height==current_size.y)){selected=output.get();matches++;}
    }
    if(matches==1){
     const bool rotated=(selected->transform%2)!=0;
     for(const auto &mode:selected->modes)sizes.emplace(rotated?mode.second:mode.first,rotated?mode.first:mode.second);
     // Some compositors advertise only the current wl_output mode. Where the
     // connector name is known, include its kernel-reported physical modes.
     if(!selected->name.empty()){
      std::error_code error;
      std::filesystem::directory_iterator end,it("/sys/class/drm",error);
      for(;!error&&it!=end;it.increment(error)){
       const std::string file=it->path().filename().string(),suffix="-"+selected->name;
       if(file.size()<suffix.size()||file.compare(file.size()-suffix.size(),suffix.size(),suffix))continue;
       // Use the host file API: locale-bearing C++ streams can resolve
       // against a different statically linked C++ runtime in the Godot host.
       const String status_path=String((it->path()/"status").string().c_str());
       if(FileAccess::get_file_as_string(status_path).strip_edges()!="connected")continue;
       const String modes_path=String((it->path()/"modes").string().c_str());
       const PackedStringArray lines=FileAccess::get_file_as_string(modes_path).split("\n",false);
       for(int line=0;line<lines.size();line++){
        const PackedStringArray dimensions=lines[line].strip_edges().split("x",false);
        if(dimensions.size()!=2||!dimensions[0].is_valid_int()||!dimensions[1].is_valid_int())continue;
        const int width=dimensions[0].to_int(),height=dimensions[1].to_int();
        if(width>0&&height>0)sizes.emplace(rotated?height:width,rotated?width:height);
       }
      }
     }
     enumerated=!sizes.empty();
    }
   }
   for(auto &output:collection.outputs)wl_output_destroy(output->proxy);
   wl_registry_destroy(registry);wl_display_disconnect(display);
  }
 }else if(driver.to_lower()=="x11"){
  if(Display *display=XOpenDisplay(nullptr)){
   XRRScreenResources *resources=XRRGetScreenResourcesCurrent(display,DefaultRootWindow(display));
   if(resources){
    for(int index=0;index<resources->noutput;index++){
     XRROutputInfo *output=XRRGetOutputInfo(display,resources,resources->outputs[index]);
     if(!output)continue;
     if(output->connection==RR_Connected&&output->crtc){
      XRRCrtcInfo *crtc=XRRGetCrtcInfo(display,resources,output->crtc);
      if(crtc&&crtc->x==position.x&&crtc->y==position.y){
       const bool rotated=crtc->rotation&(RR_Rotate_90|RR_Rotate_270);
       for(int mode=0;mode<output->nmode;mode++)for(int available=0;available<resources->nmode;available++)if(resources->modes[available].id==output->modes[mode]){
        const XRRModeInfo &value=resources->modes[available];sizes.emplace(rotated?value.height:value.width,rotated?value.width:value.height);
       }
       enumerated=!sizes.empty();
      }
      if(crtc)XRRFreeCrtcInfo(crtc);
     }
     XRRFreeOutputInfo(output);
    }
    XRRFreeScreenResources(resources);
   }
   XCloseDisplay(display);
  }
 }
#endif
 if(current_size.x>0&&current_size.y>0)sizes.emplace(current_size.x,current_size.y);
 std::vector<std::pair<int,int>> sorted(sizes.begin(),sizes.end());
 std::sort(sorted.begin(),sorted.end(),[](const auto &a,const auto &b){const int64_t aa=int64_t(a.first)*a.second,bb=int64_t(b.first)*b.second;return aa==bb?a>b:aa>bb;});
 Array modes;for(const auto &mode:sorted)if(mode.first>0&&mode.second>0)modes.push_back(Vector2i(mode.first,mode.second));
 Dictionary result;result["resolutions"]=modes;result["enumerated"]=enumerated;return result;
}
