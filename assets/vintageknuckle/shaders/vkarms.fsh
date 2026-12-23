#include entityanimated.fsh
#undef main

uniform int vkArmOpacity = 100;

void main() {
	vkShadeArm();

	if (vkArmOpacity < 0) {
		const float depthStep = 1.0 / 16777216.0;
		gl_FragDepth = max(0.0, gl_FragDepth) + 2.0 * depthStep;
	} else if (vkArmOpacity < 100) {
		vec2 p = gl_FragCoord.xy;
		vec2 cell = mod(vec2(p.x + p.y, p.x - p.y), 8.0) - 4.0;
		float ink = 1.0 - smoothstep(1.0, 9.0, dot(cell, cell));
		float opacity = float(vkArmOpacity) * 0.01;
		float contrast = min(0.4, min(opacity / 0.25, (1.0 - opacity) / 0.75));
		outColor.a *= mix(opacity + contrast * (ink - 0.25), 1.0, smoothstep(0.15, 0.50, length(camPos.xyz)));
	}
}
