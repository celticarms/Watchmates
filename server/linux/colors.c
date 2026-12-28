// Headless only. These two RGBA conversions need no ImGui context or display.
// Other UI entry points deliberately remain unavailable.
#include <stdint.h>
typedef struct {float x,y,z,w;} rgba;
static uint32_t component(float v) {
    return v <= 0 ? 0 : v >= 1 ? 255 : (uint32_t)(v*255.f + .5f);
}
uint32_t ColorConvertFloat4ToU32(const rgba *c) {
    return component(c->x) | component(c->y)<<8 | component(c->z)<<16 | component(c->w)<<24;
}
rgba ColorConvertU32ToFloat4(uint32_t c) {
    return (rgba){(c&255)/255.f, ((c>>8)&255)/255.f, ((c>>16)&255)/255.f, (c>>24)/255.f};
}
// The headless process never owns a UI context.
void *GetCurrentContext(void) { return 0; }
