# Third-party files

`syntaxes/hlsl.tmLanguage.json`, `syntaxes/glsl.tmLanguage.json`, `syntaxes/wgsl.tmLanguage.json` and
`language-configuration.json` are taken unchanged from the shader-validator VS Code extension v1.6.0,
https://github.com/antaalt/shader-validator, MIT license — see `LICENSE-shader-validator.txt`.

The language server, shader-language-server (https://github.com/antaalt/shader-sense, MIT license), is not part
of this package: its Windows build is downloaded from the shader-sense GitHub releases on the user's consent and
checked against the SHA-256 in `plugin.json` (the digests GitHub publishes for the release assets). The archive
also contains DirectX Shader Compiler: `dxcompiler.dll` (University of Illinois/NCSA license) is used;
`dxil.dll` (Microsoft Software License Terms) is not unpacked.
