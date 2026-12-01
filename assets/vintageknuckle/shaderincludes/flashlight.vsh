uniform int vkLampCount;
uniform vec4 vkLampShape;
uniform vec4 vkLampOrigin[8];
uniform vec3 vkLampAim[8];

const vec3 vkLampMean = vec3(1.0 / 3.0);
const vec3 vkLampColor = vec3(1.0, 0.8466, 0.7028);
const vec3 vkLampTint = vkLampColor / dot(vkLampColor, vkLampMean);

vec2 flashlightAt(vec4 pos, vec2 base) {
	float brightness = dot(normalize(vec3(207.0, 180.0, 128.0)), vkLampMean) * vkLampShape.w;
	float range = vkLampShape.x;
	vec2 light = vec2(0.0), peak = vec2(0.0);
	for (int i = 0; i < vkLampCount; i++) {
		vec3 offset = pos.xyz - vkLampOrigin[i].xyz;
		float distanceSq = dot(offset, offset);
		if (distanceSq >= range * range) continue;
		float distance = sqrt(distanceSq);
		float angle = distance > 0.0 ? dot(offset, vkLampAim[i]) / distance : 1.0;
		float cone = smoothstep(vkLampShape.y, vkLampShape.z, angle);
		float nearLight = min(range / 15.0, 1.0 / max(distance, 0.01)) * (1.0 - pos.w);
		float falloff = 1.0 - distance / range + nearLight * smoothstep(0.0, 1.0, range - distance);
		float center = brightness * falloff;
		vec2 added = max(vec2(0.0), vec2(center, min(center, 1.0 + pos.w / 2.0)) - base);
		light += added * (vkLampOrigin[i].w * cone);
		peak = max(peak, added);
	}
	return min(light, peak);
}

#ifdef VK_TERRAIN
in vec4 vkLampPosition;

void main() {
	vec4 light = rgba;
	float shadow = 0.0;
#if SHADOWQUALITY > 0
	vkLampShadow = blockBrightness;
	shadow = blockBrightness + vkLampPosition.w / 2.0;
#endif
	if (vkLampCount > 0) {
		float scale = 1.0;
#if DYNLIGHTS > 0
		scale = 1.05 * (1.0 + glowLevel / 4.0);
#endif
		vec2 added = flashlightAt(vkLampPosition, vec2(dot(light.rgb, vkLampMean) / scale, shadow));
		light.rgb += vkLampTint * (added.x * scale);
#if SHADOWQUALITY > 0
		vkLampShadow = min(1.0, blockBrightness + added.y);
#endif
	}
	vkShadeTerrain(light);
}
#endif
