// WGSL: fragment shader
struct Output {
    @location(0) color: vec4<f32>,
};

@fragment
fn main(@location(0) uv: vec2<f32>) -> Output {
    var out: Output;
    out.color = vec4<f32>(uv, 0.5, 1.0);
    return out;
}
