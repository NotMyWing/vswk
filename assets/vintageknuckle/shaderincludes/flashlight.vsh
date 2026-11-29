uniform int vkLampCount;
uniform vec4 vkLampShape;
uniform vec4 vkLampOrigin[8];
uniform vec3 vkLampAim[8];

vec3 flashlightAt(vec3 pos) {
	float light = 0.0;
	float range = vkLampShape.x;
	for (int i = 0; i < vkLampCount; i++) {
		vec3 offset = pos - vkLampOrigin[i].xyz;
		float distanceSq = dot(offset, offset);
		if (distanceSq >= range * range) continue;
		float angle = dot(offset, vkLampAim[i]) * inversesqrt(max(distanceSq, 0.0001));
		float cone = smoothstep(vkLampShape.y, vkLampShape.z, angle);
		light += vkLampOrigin[i].w * cone * (1.0 - sqrt(distanceSq) / range);
	}
	return vkLampShape.w * min(light, 1.22) * vec3(1.0, 0.8466, 0.7028);
}

#ifdef VK_TERRAIN
in vec3 vkLampPosition;

void main() {
	vec4 light = rgba;
	if (vkLampCount > 0) light.rgb += max(vec3(0.0), 1.0 - light.rgb) * flashlightAt(vkLampPosition);
	vkShadeTerrain(light);
}
#endif
