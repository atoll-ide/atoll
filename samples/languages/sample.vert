#version 450
// GLSL: vertex shader
layout(location = 0) in vec3 position;
layout(location = 0) out vec3 color;

uniform mat4 mvp;

void main()
{
    gl_Position = mvp * vec4(position, 1.0);
    color = normalize(position) * 0.5 + 0.5;
}
