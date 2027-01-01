using System.Runtime.InteropServices;
using System.Text;
using static PadForge.Common.Input.ScreenColor.ScreenDxgi;

namespace PadForge.Services.RemotePlay.Picture
{
    /// <summary>How the brightness and the two color differences of an NV12
    /// picture become red, green and blue.</summary>
    /// <param name="Red">Red's share of the brightness.</param>
    /// <param name="Blue">Blue's share.</param>
    /// <param name="Whole">The numbers use all of 0 to 255 and not only 16 to
    /// 235.</param>
    internal readonly record struct PictureColors(float Red, float Blue, bool Whole)
    {
        public static readonly PictureColors Bt709 = new(0.2126f, 0.0722f, false), Bt601 = new(0.299f, 0.114f, false), Bt2020 = new(0.2627f, 0.0593f, false);

        /// <summary>HDR: a number stands for so many nits (SMPTE ST 2084, PQ),
        /// and not for a share of the display's white.</summary>
        public bool Pq { get; init; }
    }

    /// <summary>
    /// What happens to a captured picture before the encoder, in a few small
    /// shaders: it is turned if the display is turned, HDR is brought to
    /// ordinary color, it shrinks to the viewer's size, the pointer goes over
    /// it at any size, and the result is written as NV12. Another PC's picture
    /// goes the way back, from NV12 to a window. Used by one thread.
    ///
    /// <para>No video processor: NVIDIA's shrinks with one sample a pixel,
    /// which breaks small text, takes no HDR picture, and costs four times as
    /// much.</para>
    /// </summary>
    internal sealed unsafe partial class PictureWork : IDisposable
    {
        private const string Shaders = """
            cbuffer Settings : register(b0)
            {
                float4 Place;  // left, top, right and bottom in the target, -1 to 1
                float White;   // 80 over the display's SDR white in nits, or 0 when the picture is ordinary already
                float Turn;    // DXGI_MODE_ROTATION
                float Shrinks; // 1 when the target is smaller than the picture
                float Half;    // half a pixel of an NV12 picture's width, and its colors
                float Red, Blue, Whole, Unused;
            };
            Texture2D Picture : register(t0);
            Texture2D Colors : register(t1);
            SamplerState Smooth : register(s0);
            struct Corner { float4 at : SV_Position; float2 uv : TEXCOORD; };

            Corner Quad(uint n : SV_VertexID)
            {
                Corner c;
                float2 p = float2(n & 1, n >> 1);
                c.at = float4(lerp(Place.xy, Place.zw, p), 0, 1);
                c.uv = Turn == 2 ? float2(p.y, 1 - p.x) : Turn == 3 ? 1 - p : Turn == 4 ? float2(1 - p.y, p.x) : p;
                return c;
            }

            // scRGB, where 1.0 is 80 nits, to sRGB. Ordinary white becomes 1. A brighter color is brought down to 1
            // by its brightest channel, and the other two follow, which keeps the hue.
            float3 Ordinary(float3 v)
            {
                v = max(v, 0) * White;
                v /= max(1, max(v.r, max(v.g, v.b)));
                return v <= 0.0031308 ? 12.92 * v : 1.055 * pow(abs(v), 1 / 2.4) - 0.055;
            }

            float4 Take(float2 uv) { return Picture.SampleLevel(Smooth, uv, 0); }
            float3 Color(float2 uv) { float3 v = Take(uv).rgb; return White > 0 ? Ordinary(v) : v; }

            // Four samples inside the target pixel's area. Each averages up to 2x2 pixels, so nothing is skipped down to a quarter of the size.
            float4 Scene(Corner c) : SV_Target
            {
                float2 d = fwidth(c.uv) * 0.25 * Shrinks;
                return float4((Color(c.uv - d) + Color(c.uv + d) + Color(c.uv + float2(d.x, -d.y)) + Color(c.uv + float2(-d.x, d.y))) / 4, 1);
            }

            float4 Shape(Corner c) : SV_Target
            {
                float2 d = fwidth(c.uv) * 0.25;
                return (Take(c.uv - d) + Take(c.uv + d) + Take(c.uv + float2(d.x, -d.y)) + Take(c.uv + float2(-d.x, d.y))) / 4;
            }

            // BT.709, limited range, one plane of NV12 each.
            float Luma(Corner c) : SV_Target { return (dot(Take(c.uv).rgb, float3(0.2126, 0.7152, 0.0722)) * 219 + 16) / 255; }

            // Color sits at the left pixel of each pair and between the two rows: a quarter, a half and a quarter of the pixels around it.
            float2 Chroma(Corner c) : SV_Target
            {
                float2 px = float2(fwidth(c.uv.x) / 2, 0);
                float3 v = (Take(c.uv).rgb + Take(c.uv - px).rgb) / 2;
                float y = dot(v, float3(0.2126, 0.7152, 0.0722));
                return (float2((v.b - y) / 1.8556, (v.r - y) / 1.5748) * 224 + 128) / 255;
            }

            // And back. The color of a pixel is looked up where it sits, half a pixel to the right of the pixel's own place.
            float3 Rgb(float2 uv)
            {
                float y = (Take(uv).r * 255 - 16 * (1 - Whole)) / (219 + 36 * Whole);
                float2 c = (Colors.SampleLevel(Smooth, uv + float2(Half, 0), 0).rg * 255 - 128) / (224 + 31 * Whole);
                float r = y + 2 * (1 - Red) * c.y, b = y + 2 * (1 - Blue) * c.x;
                return float3(r, (y - Red * r - Blue * b) / (1 - Red - Blue), b);
            }

            float4 Watched(Corner c) : SV_Target
            {
                float2 d = fwidth(c.uv) * 0.25;
                [branch] if (Shrinks == 0) return float4(Rgb(c.uv), 1);
                return float4((Rgb(c.uv - d) + Rgb(c.uv + d) + Rgb(c.uv + float2(d.x, -d.y)) + Rgb(c.uv + float2(-d.x, d.y))) / 4, 1);
            }
            """;

        [StructLayout(LayoutKind.Sequential)]
        private struct Settings { public float X0, Y0, X1, Y1, White, Turn, Shrinks, Half, Red, Blue, Whole, Unused; }

        /// <summary>The formats of NV12's two planes: R8 for the brightness,
        /// R8G8 at half the size for the color.</summary>
        private const uint FormatR8 = 61, FormatR8G8 = 49;

        private static readonly Lazy<byte[][]> s_compiled = new(() =>
        [
            Compile("Quad", "vs_4_0"), Compile("Scene", "ps_4_0"), Compile("Shape", "ps_4_0"),
            Compile("Luma", "ps_4_0"), Compile("Chroma", "ps_4_0"), Compile("Watched", "ps_4_0"),
        ]);

        private readonly nint _device, _context;
        private readonly List<nint> _made = new();
        private readonly nint _turns, _quad, _scene, _shape, _luma, _chroma, _watched, _smooth, _settings, _over, _invert;
        private readonly Dictionary<(nint Texture, uint Format), nint> _views = new(), _targets = new();

        public PictureWork(nint device, nint context)
        {
            (_device, _context) = (device, context);
            try
            {
                const int CreateVertexShader = 12, CreatePixelShader = 15;
                byte[][] code = s_compiled.Value;
                _turns = Kept(Com.Query(context, StreamGpu.IID_ID3D11Multithread));
                _quad = Shader(CreateVertexShader, code[0]);
                _scene = Shader(CreatePixelShader, code[1]);
                _shape = Shader(CreatePixelShader, code[2]);
                _luma = Shader(CreatePixelShader, code[3]);
                _chroma = Shader(CreatePixelShader, code[4]);
                _watched = Shader(CreatePixelShader, code[5]);

                nint made;
                uint* sampler = stackalloc uint[13]; // D3D11_SAMPLER_DESC: linear, clamped, every mip
                new Span<uint>(sampler, 13).Clear();
                sampler[0] = 0x15;
                sampler[1] = sampler[2] = sampler[3] = 3;
                sampler[5] = sampler[6] = 1;
                ((float*)sampler)[12] = float.MaxValue;
                Com.Check(((delegate* unmanaged[Stdcall]<nint, uint*, nint*, int>)Slot(device, 23))(device, sampler, &made), "CreateSamplerState");
                _smooth = Kept(made);
                uint* buffer = stackalloc uint[6] { (uint)sizeof(Settings), 0, 4, 0, 0, 0 }; // D3D11_BUFFER_DESC: a constant buffer
                Com.Check(((delegate* unmanaged[Stdcall]<nint, uint*, void*, nint*, int>)Slot(device, 3))(device, buffer, null, &made), "CreateBuffer");
                _settings = Kept(made);
                _over = Blend(2, 6);    // ONE and INV_SRC_ALPHA: colors already multiplied by their alpha
                _invert = Blend(10, 4); // INV_DEST_COLOR and INV_SRC_COLOR: white turns what is under it around
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private nint Kept(nint com)
        {
            _made.Add(com);
            return com;
        }

        private static byte[] Compile(string entry, string target, string shaders = Shaders)
        {
            const uint Optimized = 1 << 15; // D3DCOMPILE_OPTIMIZATION_LEVEL3
            byte[] text = Encoding.ASCII.GetBytes(shaders);
            nint code, errors;
            int hr;
            fixed (byte* p = text) hr = D3DCompile(p, text.Length, 0, 0, 0, entry, target, Optimized, 0, out code, out errors);
            string said = errors == 0 ? string.Empty : Marshal.PtrToStringAnsi((nint)((delegate* unmanaged[Stdcall]<nint, void*>)Slot(errors, 3))(errors));
            Release(ref errors);
            Com.Check(hr, "D3DCompile " + entry + " " + said);
            void* data = ((delegate* unmanaged[Stdcall]<nint, void*>)Slot(code, 3))(code);
            nint size = ((delegate* unmanaged[Stdcall]<nint, nint>)Slot(code, 4))(code);
            byte[] bytes = new ReadOnlySpan<byte>(data, (int)size).ToArray();
            Release(ref code);
            return bytes;
        }

        private nint Shader(int slot, byte[] code)
        {
            nint made;
            fixed (byte* p = code)
                Com.Check(((delegate* unmanaged[Stdcall]<nint, void*, nint, nint, nint*, int>)Slot(_device, slot))(_device, p, code.Length, 0, &made), "Create a shader");
            return Kept(made);
        }

        private nint Blend(uint source, uint target)
        {
            uint* desc = stackalloc uint[2 + 8 * 8]; // D3D11_BLEND_DESC: two BOOL, then eight targets of eight fields
            new Span<uint>(desc, 66).Clear();
            desc[2] = 1; desc[3] = source; desc[4] = target; desc[5] = 1; desc[6] = 1; desc[7] = 2; desc[8] = 1; desc[9] = 7;
            nint made;
            Com.Check(((delegate* unmanaged[Stdcall]<nint, uint*, nint*, int>)Slot(_device, 20))(_device, desc, &made), "CreateBlendState");
            return Kept(made);
        }

        /// <summary>The texture as a source. For NV12 the format names the
        /// plane. 0 takes the texture's own.</summary>
        private nint View(nint texture, uint format = 0)
        {
            if (_views.TryGetValue((texture, format), out nint view)) return view;
            uint* desc = stackalloc uint[6] { format, 4, 0, 1, 0, 0 }; // D3D11_SHADER_RESOURCE_VIEW_DESC: format, TEXTURE2D, one mip from 0
            Com.Check(((delegate* unmanaged[Stdcall]<nint, nint, void*, nint*, int>)Slot(_device, 7))(_device, texture, format == 0 ? null : desc, &view), "CreateShaderResourceView");
            return _views[(texture, format)] = view;
        }

        /// <summary>The texture as a target, with the format as for a
        /// source.</summary>
        private nint Target(nint texture, uint format)
        {
            if (_targets.TryGetValue((texture, format), out nint view)) return view;
            uint* desc = stackalloc uint[5] { format, 4, 0, 0, 0 }; // D3D11_RENDER_TARGET_VIEW_DESC: format, TEXTURE2D, mip 0
            Com.Check(((delegate* unmanaged[Stdcall]<nint, nint, void*, nint*, int>)Slot(_device, 9))(_device, texture, format == 0 ? null : desc, &view), "CreateRenderTargetView");
            return _targets[(texture, format)] = view;
        }

        /// <summary>Lets go of every texture used so far. Called before one of
        /// them goes away.</summary>
        public void Forget()
        {
            foreach (nint view in _views.Values) Marshal.Release(view);
            foreach (nint view in _targets.Values) Marshal.Release(view);
            _views.Clear();
            _targets.Clear();
        }

        public void Dispose()
        {
            Forget();
            foreach (nint made in _made) Marshal.Release(made);
            _made.Clear();
        }

        /// <param name="colors">The view of an NV12 picture's second plane, or
        /// 0.</param>
        private void Draw(nint shader, nint blend, nint source, nint target, int width, int height, in Settings settings, nint colors = 0)
        {
            nint c = _context, buffer = _settings, sampler = _smooth;
            nint* views = stackalloc nint[2] { source, colors }, none = stackalloc nint[2];
            fixed (Settings* p = &settings)
                ((delegate* unmanaged[Stdcall]<nint, nint, uint, void*, void*, uint, uint, void>)Slot(c, 48))(c, _settings, 0, null, p, 0, 0); // UpdateSubresource
            float* port = stackalloc float[6] { 0, 0, width, height, 0, 1 };
            ((delegate* unmanaged[Stdcall]<nint, void>)Slot(_turns, 3))(_turns);                                   // Enter: an encoder's thread may use the same context
            ((delegate* unmanaged[Stdcall]<nint, uint, nint*, nint, void>)Slot(c, 33))(c, 1, &target, 0);          // OMSetRenderTargets
            ((delegate* unmanaged[Stdcall]<nint, uint, float*, void>)Slot(c, 44))(c, 1, port);                     // RSSetViewports
            ((delegate* unmanaged[Stdcall]<nint, uint, void>)Slot(c, 24))(c, 5);                                   // a triangle strip
            ((delegate* unmanaged[Stdcall]<nint, nint, nint*, uint, void>)Slot(c, 11))(c, _quad, null, 0);         // VSSetShader
            ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)Slot(c, 7))(c, 0, 1, &buffer);           // VSSetConstantBuffers
            ((delegate* unmanaged[Stdcall]<nint, nint, nint*, uint, void>)Slot(c, 9))(c, shader, null, 0);         // PSSetShader
            ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)Slot(c, 16))(c, 0, 1, &buffer);          // PSSetConstantBuffers
            ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)Slot(c, 10))(c, 0, 1, &sampler);         // PSSetSamplers
            ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)Slot(c, 8))(c, 0, 2, views);             // PSSetShaderResources
            ((delegate* unmanaged[Stdcall]<nint, nint, float*, uint, void>)Slot(c, 35))(c, blend, null, uint.MaxValue); // OMSetBlendState
            ((delegate* unmanaged[Stdcall]<nint, uint, uint, void>)Slot(c, 13))(c, 4, 0);                          // Draw
            // Let go of both, so each can be the other in the next step.
            ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)Slot(c, 8))(c, 0, 2, none);
            ((delegate* unmanaged[Stdcall]<nint, uint, nint*, nint, void>)Slot(c, 33))(c, 0, null, 0);
            ((delegate* unmanaged[Stdcall]<nint, void>)Slot(_turns, 4))(_turns);                                   // Leave
        }

        /// <summary>The display's picture over all of the target.</summary>
        /// <param name="shrinks">Whether the target is smaller. At the same
        /// size the copy is exact.</param>
        /// <param name="turn">DXGI_MODE_ROTATION: 1 for none, 2, 3 and 4 for
        /// 90, 180 and 270 degrees.</param>
        /// <param name="sdrWhite">The display's SDR white in nits for an HDR
        /// picture, and 0 for an ordinary one.</param>
        public void Scene(nint picture, nint target, int width, int height, bool shrinks, int turn, float sdrWhite)
            => Draw(_scene, 0, View(picture), Target(target, 0), width, height, new Settings
            {
                X0 = -1, Y0 = 1, X1 = 1, Y1 = -1, White = sdrWhite > 0 ? 80 / sdrWhite : 0, Turn = turn, Shrinks = shrinks ? 1 : 0,
            });

        /// <summary>The pointer's two images at a place in the target's
        /// pixels. Either may be 0.</summary>
        public void Pointer(nint colors, nint invert, nint target, int width, int height, (float X, float Y, float Width, float Height) at)
        {
            var place = At(at, width, height);
            if (colors != 0) Draw(_shape, _over, View(colors), Target(target, 0), width, height, place);
            if (invert != 0) Draw(_shape, _invert, View(invert), Target(target, 0), width, height, place);
        }

        private static Settings At((float X, float Y, float Width, float Height) at, int width, int height) => new()
        {
            X0 = at.X / width * 2 - 1, Y0 = 1 - at.Y / height * 2,
            X1 = (at.X + at.Width) / width * 2 - 1, Y1 = 1 - (at.Y + at.Height) / height * 2, Turn = 1,
        };

        /// <summary>BGRA to NV12 of the same size.</summary>
        public void ToNv12(nint bgra, nint nv12, int width, int height)
        {
            var all = new Settings { X0 = -1, Y0 = 1, X1 = 1, Y1 = -1, Turn = 1 };
            Draw(_luma, 0, View(bgra), Target(nv12, FormatR8), width, height, all);
            Draw(_chroma, 0, View(bgra), Target(nv12, FormatR8G8), width / 2, height / 2, all);
        }

        /// <summary>Another PC's picture at a place in the target, and black
        /// around it.</summary>
        public void Watched(nint nv12, int pictureWidth, PictureColors colors, nint target, int width, int height, (int X, int Y, int Width, int Height) at)
        {
            nint into = Target(target, 0);
            float* black = stackalloc float[4] { 0, 0, 0, 1 };
            ((delegate* unmanaged[Stdcall]<nint, nint, float*, void>)Slot(_context, 50))(_context, into, black); // ClearRenderTargetView
            var settings = At(at, width, height);
            settings.Shrinks = at.Width < pictureWidth ? 1 : 0;
            settings.Half = 0.5f / pictureWidth;
            (settings.Red, settings.Blue, settings.Whole) = (colors.Red, colors.Blue, colors.Whole ? 1 : 0);
            Draw(_watched, 0, View(nv12, FormatR8), into, width, height, settings, View(nv12, FormatR8G8));
        }

        /// <summary>A pointer shape as Desktop Duplication hands it over, as
        /// two images: colors multiplied by their alpha, and what turns the
        /// picture under it around. An image with nothing in it is
        /// null.</summary>
        /// <param name="type">DXGI_OUTDUPL_POINTER_SHAPE_TYPE.</param>
        public static (uint[] Colors, uint[] Invert, int Width, int Height) Split(int type, int width, int height, int pitch, ReadOnlySpan<byte> data)
        {
            const int Monochrome = 1, MaskedColor = 4;
            bool mono = type == Monochrome; // an AND mask above an XOR mask, one bit a pixel
            int rows = mono ? height / 2 : height;
            uint[] colors = new uint[width * rows], invert = new uint[width * rows];
            bool anyColor = false, anyInvert = false;
            for (int y = 0; y < rows; y++)
                for (int x = 0; x < width; x++)
                {
                    int i = y * width + x;
                    if (mono)
                    {
                        int bit = 7 - x % 8;
                        bool and = (data[y * pitch + x / 8] >> bit & 1) != 0, xor = (data[(y + rows) * pitch + x / 8] >> bit & 1) != 0;
                        if (!and) colors[i] = xor ? 0xFFFFFFFF : 0xFF000000;
                        else if (xor) invert[i] = 0xFFFFFFFF;
                    }
                    else
                    {
                        uint v = MemoryMarshal.Read<uint>(data[(y * pitch + x * 4)..]), a = v >> 24;
                        if (type == MaskedColor) // alpha 0 replaces the pixel, alpha 255 is XOR
                        {
                            if (a == 0) colors[i] = v | 0xFF000000;
                            else invert[i] = v & 0xFFFFFF;
                        }
                        else
                        {
                            static uint Times(uint c, uint a) => (c * a + 127) / 255;
                            colors[i] = a << 24 | Times(v >> 16 & 0xFF, a) << 16 | Times(v >> 8 & 0xFF, a) << 8 | Times(v & 0xFF, a);
                        }
                    }
                    anyColor |= colors[i] != 0;
                    anyInvert |= (invert[i] & 0xFFFFFF) != 0;
                }
            return (anyColor ? colors : null, anyInvert ? invert : null, width, rows);
        }

        /// <summary>Where the pointer goes in a viewer's picture. The tip
        /// stays where it is at every size.</summary>
        /// <param name="scale">The viewer's width over the display's.</param>
        /// <param name="size">How many times its own size the user wants
        /// it.</param>
        public static (float X, float Y, float Width, float Height) PointerPlace(int x, int y, int hotX, int hotY, int width, int height, float scale, float size)
            => ((x + hotX) * scale - hotX * scale * size, (y + hotY) * scale - hotY * scale * size, width * scale * size, height * scale * size);

        [DllImport("d3dcompiler_47.dll")]
        private static extern int D3DCompile(byte* source, nint size, nint name, nint defines, nint include,
            [MarshalAs(UnmanagedType.LPStr)] string entry, [MarshalAs(UnmanagedType.LPStr)] string target, uint flags1, uint flags2,
            out nint code, out nint errors);
    }
}
