using UnityEngine;

namespace L2.Rendering
{
    /// <summary>
    /// CPU/GPU helpers to honor UE2 channel compositing (Opacity α replaces Diffuse α;
    /// SpecularityMask / SelfIlluminationMask multiply).
    /// </summary>
    public static class Ue2ChannelTextureBake
    {
        /// <summary>
        /// UE2: Opacity material's alpha replaces Diffuse alpha. RGB from <paramref name="diffuse"/>
        /// (or white), A from <paramref name="opacity"/> alpha (or luminance if opaque).
        /// </summary>
        public static Texture2D BakeDiffuseWithOpacity(Texture diffuse, Texture opacity)
        {
            if (diffuse == null && opacity == null)
                return null;
            if (opacity == null)
                return CopyReadable(diffuse);
            if (diffuse == null)
                return CopyReadable(opacity);

            var d = ReadPixels(diffuse);
            var o = ReadPixels(opacity);
            int w = d.width;
            int h = d.height;
            if (o.width != w || o.height != h)
                o = Resample(o, w, h);

            var outTex = new Texture2D(w, h, TextureFormat.RGBA32, false, false)
            {
                name = $"{diffuse.name}_opac",
                wrapMode = diffuse.wrapMode,
                filterMode = diffuse.filterMode,
            };
            var dp = d.GetPixels32();
            var op = o.GetPixels32();
            // Match convert BrushOpacityBake: prefer Opacity α; if nearly opaque (A≥250),
            // use max RGB (grayscale opacity sheets).
            var r = new Color32[dp.Length];
            for (int i = 0; i < dp.Length; i++)
            {
                byte a = op[i].a < 250
                    ? op[i].a
                    : (byte)Mathf.Max(op[i].r, Mathf.Max(op[i].g, op[i].b));
                r[i] = new Color32(dp[i].r, dp[i].g, dp[i].b, a);
            }

            outTex.SetPixels32(r);
            outTex.Apply(false, true);
            Object.DestroyImmediate(d);
            if (!ReferenceEquals(o, opacity))
                Object.DestroyImmediate(o);
            return outTex;
        }

        /// <summary>
        /// Pack specular RGB with mask α (smoothness / intensity). If only mask, RGB=white, A=mask.
        /// </summary>
        public static Texture2D BakeSpecularWithMask(Texture specular, Texture mask)
        {
            if (specular == null && mask == null)
                return null;
            if (mask == null)
                return CopyReadable(specular);
            if (specular == null)
            {
                var m = ReadPixels(mask);
                var px = m.GetPixels32();
                for (int i = 0; i < px.Length; i++)
                {
                    byte a = px[i].a < 255 ? px[i].a
                        : (byte)((px[i].r * 30 + px[i].g * 59 + px[i].b * 11) / 100);
                    px[i] = new Color32(255, 255, 255, a);
                }

                m.SetPixels32(px);
                m.Apply(false, true);
                m.name = $"{mask.name}_specmask";
                return m;
            }

            var s = ReadPixels(specular);
            var mk = ReadPixels(mask);
            int w = s.width;
            int h = s.height;
            if (mk.width != w || mk.height != h)
                mk = Resample(mk, w, h);
            var sp = s.GetPixels32();
            var mp = mk.GetPixels32();
            var r = new Color32[sp.Length];
            for (int i = 0; i < sp.Length; i++)
            {
                byte a = mp[i].a < 255 ? mp[i].a
                    : (byte)((mp[i].r * 30 + mp[i].g * 59 + mp[i].b * 11) / 100);
                r[i] = new Color32(sp[i].r, sp[i].g, sp[i].b, a);
            }

            var outTex = new Texture2D(w, h, TextureFormat.RGBA32, false, false)
            {
                name = $"{specular.name}_spec",
                wrapMode = specular.wrapMode,
                filterMode = specular.filterMode,
            };
            outTex.SetPixels32(r);
            outTex.Apply(false, true);
            Object.DestroyImmediate(s);
            if (!ReferenceEquals(mk, mask))
                Object.DestroyImmediate(mk);
            return outTex;
        }

        /// <summary>SelfIllumination RGB × mask α (or luminance).</summary>
        public static Texture2D BakeEmissionWithMask(Texture emission, Texture mask)
        {
            if (emission == null && mask == null)
                return null;
            if (mask == null)
                return CopyReadable(emission);
            if (emission == null)
                return CopyReadable(mask);

            var e = ReadPixels(emission);
            var m = ReadPixels(mask);
            int w = e.width;
            int h = e.height;
            if (m.width != w || m.height != h)
                m = Resample(m, w, h);
            var ep = e.GetPixels32();
            var mp = m.GetPixels32();
            var r = new Color32[ep.Length];
            for (int i = 0; i < ep.Length; i++)
            {
                float a = mp[i].a / 255f;
                if (mp[i].a == 255)
                    a = (mp[i].r * 30 + mp[i].g * 59 + mp[i].b * 11) / 25500f;
                r[i] = new Color32(
                    (byte)Mathf.Clamp(Mathf.RoundToInt(ep[i].r * a), 0, 255),
                    (byte)Mathf.Clamp(Mathf.RoundToInt(ep[i].g * a), 0, 255),
                    (byte)Mathf.Clamp(Mathf.RoundToInt(ep[i].b * a), 0, 255),
                    255);
            }

            var outTex = new Texture2D(w, h, TextureFormat.RGBA32, false, false)
            {
                name = $"{emission.name}_emit",
                wrapMode = emission.wrapMode,
                filterMode = emission.filterMode,
            };
            outTex.SetPixels32(r);
            outTex.Apply(false, true);
            Object.DestroyImmediate(e);
            if (!ReferenceEquals(m, mask))
                Object.DestroyImmediate(m);
            return outTex;
        }

        /// <summary>
        /// UT2/Interlude <c>HandleCombinedMaterial</c> color ops for two bitmaps (+ optional mask).
        /// Alpha follows <paramref name="alphaOp"/> when both sources have alpha.
        /// </summary>
        public static Texture2D BakeCombiner(
            Texture material1,
            Texture material2,
            Texture mask,
            string combineOperation,
            string alphaOperation,
            bool invertMask,
            bool modulate2X,
            bool modulate4X)
        {
            if (material1 == null && material2 == null)
                return null;
            if (material1 == null)
                return CopyReadable(material2);
            if (material2 == null)
                return CopyReadable(material1);

            var a = ReadPixels(material1);
            var b = ReadPixels(material2);
            int w = Mathf.Max(a.width, b.width);
            int h = Mathf.Max(a.height, b.height);
            if (a.width != w || a.height != h)
                a = Resample(a, w, h);
            if (b.width != w || b.height != h)
                b = Resample(b, w, h);

            Texture2D mTex = null;
            Color32[] mp = null;
            if (mask != null)
            {
                mTex = ReadPixels(mask);
                if (mTex.width != w || mTex.height != h)
                    mTex = Resample(mTex, w, h);
                mp = mTex.GetPixels32();
            }

            var ap = a.GetPixels32();
            var bp = b.GetPixels32();
            var r = new Color32[ap.Length];
            string op = combineOperation ?? "CO_Multiply";
            float mul = modulate4X ? 4f : modulate2X ? 2f : 1f;

            for (int i = 0; i < ap.Length; i++)
            {
                Color c1 = (Color)ap[i];
                Color c2 = (Color)bp[i];
                Color c;
                switch (op)
                {
                    case "CO_Use_Color_From_Material1":
                        c = c1;
                        break;
                    case "CO_Use_Color_From_Material2":
                        c = c2;
                        break;
                    case "CO_Use_Color_From_Mask":
                        c = mp != null ? (Color)mp[i] : c1;
                        break;
                    case "CO_Add":
                        c = c1 + c2;
                        break;
                    case "CO_Subtract":
                        c = c1 - c2;
                        break;
                    case "CO_AlphaBlend_With_Mask":
                    {
                        // Non-swapped both-bitmap: TEXTURE=M2, CURRENT=M1 → M2*α + M1*(1-α)
                        float alpha = MaskAlpha(mp, i, c2);
                        if (invertMask) alpha = 1f - alpha;
                        c = c2 * alpha + c1 * (1f - alpha);
                        break;
                    }
                    case "CO_Add_With_Mask_Modulation":
                    {
                        // After UT2 swap-to-bitmap-as-TEXTURE: rgb = tex.rgb + tex.a * current.rgb
                        // Here treat material2 as TEXTURE when both are bitmaps (caller should
                        // pass oscillator/simple as material2 when nested). Fallback: M1 tex.
                        c = c2 + c1 * c2.a;
                        break;
                    }
                    default: // CO_Multiply
                        c = c1 * c2 * mul;
                        break;
                }

                float aa = CombineAlpha(c1.a, c2.a, mp, i, alphaOperation, invertMask);
                c.r = Mathf.Clamp01(c.r);
                c.g = Mathf.Clamp01(c.g);
                c.b = Mathf.Clamp01(c.b);
                c.a = Mathf.Clamp01(aa);
                r[i] = c;
            }

            var outTex = new Texture2D(w, h, TextureFormat.RGBA32, false, false)
            {
                name = $"{material1.name}_x_{material2.name}",
                wrapMode = material1.wrapMode,
                filterMode = material1.filterMode,
            };
            outTex.SetPixels32(r);
            outTex.Apply(false, false);
            Object.DestroyImmediate(a);
            Object.DestroyImmediate(b);
            if (mTex != null)
                Object.DestroyImmediate(mTex);
            return outTex;
        }

        /// <summary>
        /// CO_Add_With_Mask_Modulation with explicit TEXTURE (bitmap) + CURRENT (prior stage).
        /// Result = tex.rgb + tex.a * current.rgb (D3DTOP_MODULATEALPHA_ADDCOLOR).
        /// </summary>
        public static Texture2D BakeModulateAlphaAdd(Texture current, Texture texture)
        {
            if (texture == null) return CopyReadable(current);
            if (current == null) return CopyReadable(texture);
            var cur = ReadPixels(current);
            var tex = ReadPixels(texture);
            int w = Mathf.Max(cur.width, tex.width);
            int h = Mathf.Max(cur.height, tex.height);
            if (cur.width != w || cur.height != h) cur = Resample(cur, w, h);
            if (tex.width != w || tex.height != h) tex = Resample(tex, w, h);
            var cp = cur.GetPixels32();
            var tp = tex.GetPixels32();
            var r = new Color32[cp.Length];
            for (int i = 0; i < cp.Length; i++)
            {
                Color c0 = cp[i];
                Color t = tp[i];
                var c = t + c0 * t.a;
                c.a = Mathf.Clamp01(c0.a * t.a);
                r[i] = new Color(Mathf.Clamp01(c.r), Mathf.Clamp01(c.g), Mathf.Clamp01(c.b), c.a);
            }
            var outTex = new Texture2D(w, h, TextureFormat.RGBA32, false, false)
            {
                name = $"{texture.name}_madd",
                wrapMode = texture.wrapMode,
                filterMode = texture.filterMode,
            };
            outTex.SetPixels32(r);
            outTex.Apply(false, false);
            Object.DestroyImmediate(cur);
            Object.DestroyImmediate(tex);
            return outTex;
        }

        public static Texture2D SolidColor(Color color, string name, int size = 4)
        {
            var t = new Texture2D(size, size, TextureFormat.RGBA32, false, false) { name = name };
            var px = new Color32[size * size];
            var c = (Color32)color;
            for (int i = 0; i < px.Length; i++) px[i] = c;
            t.SetPixels32(px);
            t.Apply(false, true);
            return t;
        }

        static float MaskAlpha(Color32[] mp, int i, Color fallback)
        {
            if (mp == null) return fallback.a;
            var m = mp[i];
            if (m.a < 250) return m.a / 255f;
            return Mathf.Max(m.r, Mathf.Max(m.g, m.b)) / 255f;
        }

        static float CombineAlpha(
            float a1, float a2, Color32[] mp, int i, string alphaOp, bool invertMask)
        {
            string ao = alphaOp ?? "AO_Use_Mask";
            switch (ao)
            {
                case "AO_Use_Alpha_From_Material1":
                    return a1;
                case "AO_Use_Alpha_From_Material2":
                    return a2;
                case "AO_Add":
                    return Mathf.Clamp01(a1 + a2);
                case "AO_Multiply":
                    return a1 * a2;
                default: // AO_Use_Mask
                {
                    float a = mp != null ? MaskAlpha(mp, i, new Color(0, 0, 0, a1)) : a1 * a2;
                    return invertMask ? 1f - a : a;
                }
            }
        }

        /// <summary>
        /// CPU bake of UT2 <c>UTexModifier::GetMatrix</c> into a Texture2D (static snapshot at t=0).
        /// Oscillator phase still offsets UV at t=0; live pan/osc → P6.3.
        /// </summary>
        public static Texture2D BakeTexModifierUv(
            Texture source,
            MaterialMetaChannelLookup.TexModifierCache mod,
            float timeSeconds = 0f)
        {
            if (source == null || mod == null)
                return null;
            if (!NeedsUvBake(mod, timeSeconds))
                return CopyReadable(source);

            var src = ReadPixels(source);
            int w = src.width;
            int h = src.height;
            BuildTexMatrix(mod, w, h, timeSeconds,
                out float m00, out float m01, out float m10, out float m11, out float m20, out float m21);

            var sp = src.GetPixels32();
            var r = new Color32[sp.Length];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    float u = (x + 0.5f) / w;
                    float v = (y + 0.5f) / h;
                    // Row-vector UV * matrix (UE FMatrix layout for 2D texgen).
                    float u2 = u * m00 + v * m10 + m20;
                    float v2 = u * m01 + v * m11 + m21;
                    r[y * w + x] = SampleBilinearWrap(sp, w, h, u2, v2);
                }
            }

            var outTex = new Texture2D(w, h, TextureFormat.RGBA32, false, false)
            {
                name = source.name + "_uv",
                wrapMode = source.wrapMode,
                filterMode = source.filterMode,
            };
            outTex.SetPixels32(r);
            outTex.Apply(false, false);
            Object.DestroyImmediate(src);
            return outTex;
        }

        static bool NeedsUvBake(MaterialMetaChannelLookup.TexModifierCache mod, float t)
        {
            if (mod.UOffset != 0f || mod.VOffset != 0f) return true;
            if (Mathf.Abs(mod.UScale - 1f) > 1e-5f || Mathf.Abs(mod.VScale - 1f) > 1e-5f) return true;
            if (mod.RotationYaw != 0 || mod.RotationPitch != 0 || mod.RotationRoll != 0) return true;
            if (mod.UOscillationAmplitude != 0f || mod.VOscillationAmplitude != 0f) return true;
            if (mod.PanRate != 0f && t != 0f) return true;
            string mt = mod.ModifierType ?? "";
            // Even at t=0, oscillator phase can shift UV (WaterShader01 TexOscillator0).
            if (mt.IndexOf("Oscillator", System.StringComparison.OrdinalIgnoreCase) >= 0
                && (mod.UOscillationPhase != 0f || mod.VOscillationPhase != 0f
                    || mod.UOscillationAmplitude != 0f || mod.VOscillationAmplitude != 0f))
                return true;
            if (mt.IndexOf("Rotator", System.StringComparison.OrdinalIgnoreCase) >= 0
                && (mod.RotationYaw != 0 || mod.RotationPitch != 0 || mod.RotationRoll != 0))
                return true;
            if (mt.IndexOf("Scaler", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            return false;
        }

        /// <summary>UT2 UnMaterial.cpp GetMatrix — TexPanner / Oscillator / Rotator / Scaler.</summary>
        static void BuildTexMatrix(
            MaterialMetaChannelLookup.TexModifierCache mod,
            int uSize, int vSize, float timeSeconds,
            out float m00, out float m01, out float m10, out float m11, out float m20, out float m21)
        {
            m00 = 1f; m01 = 0f; m10 = 0f; m11 = 1f; m20 = 0f; m21 = 0f;
            string mt = mod.ModifierType ?? "";

            if (mt.IndexOf("Scaler", System.StringComparison.OrdinalIgnoreCase) >= 0)
            {
                m00 = 1f / mod.UScale;
                m11 = 1f / mod.VScale;
                m20 = uSize > 0 ? mod.UOffset / uSize : 0f;
                m21 = vSize > 0 ? mod.VOffset / vSize : 0f;
                return;
            }

            if (mt.IndexOf("Panner", System.StringComparison.OrdinalIgnoreCase) >= 0
                && mt.IndexOf("Oscillator", System.StringComparison.OrdinalIgnoreCase) < 0)
            {
                // PanDirection from PanYaw (rotator units); default forward when yaw=0 → (1,0) via Vector().
                float yawRad = mod.PanYaw * (Mathf.PI * 2f / 65536f);
                float dx = Mathf.Cos(yawRad);
                float dy = Mathf.Sin(yawRad);
                const float panMax = 8f;
                m20 = ModRange(timeSeconds * mod.PanRate * dx, panMax);
                m21 = ModRange(timeSeconds * mod.PanRate * dy, panMax);
                return;
            }

            if (mt.IndexOf("Rotator", System.StringComparison.OrdinalIgnoreCase) >= 0)
            {
                // TR_FixedRotation (default): FRotationMatrix(Rotation) at authored angles.
                int yaw = mod.RotationYaw & 0xFFFF;
                int pitch = mod.RotationPitch & 0xFFFF;
                int roll = mod.RotationRoll & 0xFFFF;
                if (mt.IndexOf("Constantly", System.StringComparison.OrdinalIgnoreCase) >= 0
                    || string.Equals(mod.TexRotationType, "TR_ConstantlyRotating",
                        System.StringComparison.OrdinalIgnoreCase))
                {
                    yaw = ((int)(mod.RotationYaw * timeSeconds)) & 0xFFFF;
                    pitch = ((int)(mod.RotationPitch * timeSeconds)) & 0xFFFF;
                    roll = ((int)(mod.RotationRoll * timeSeconds)) & 0xFFFF;
                }

                RotationMatrix(pitch, yaw, roll,
                    out m00, out m01, out m10, out m11, out m20, out m21);
                ApplyUvPivot(ref m00, ref m01, ref m10, ref m11, ref m20, ref m21,
                    mod.UOffset, mod.VOffset, uSize, vSize);
                return;
            }

            // TexOscillator / TexOscillatorTriggered (bake uses FakeTime=timeSeconds; callers pass 0).
            float su = timeSeconds * mod.UOscillationRate;
            float sv = timeSeconds * mod.VOscillationRate;
            ApplyOscillationAxis(mod.UOscillationType, mod.UOscillationAmplitude, mod.UOscillationPhase, su,
                isU: true, ref m00, ref m01, ref m10, ref m11, ref m20, ref m21);
            ApplyOscillationAxis(mod.VOscillationType, mod.VOscillationAmplitude, mod.VOscillationPhase, sv,
                isU: false, ref m00, ref m01, ref m10, ref m11, ref m20, ref m21);
            ApplyUvPivot(ref m00, ref m01, ref m10, ref m11, ref m20, ref m21,
                mod.UOffset, mod.VOffset, uSize, vSize);
        }

        static void ApplyOscillationAxis(
            string type, float amp, float phase, float s, bool isU,
            ref float m00, ref float m01, ref float m10, ref float m11, ref float m20, ref float m21)
        {
            string t = type ?? "OT_Pan";
            float frac = s - Mathf.Floor(s);
            float d;
            if (t.Equals("OT_Stretch", System.StringComparison.OrdinalIgnoreCase))
            {
                d = amp * Mathf.Sin(2f * Mathf.PI * frac + 2f * Mathf.PI * phase);
                if (isU) m00 = 1f + d;
                else m11 = 1f + d;
            }
            else if (t.Equals("OT_StretchRepeat", System.StringComparison.OrdinalIgnoreCase))
            {
                d = amp * Mathf.Sin(0.5f * Mathf.PI * frac + 2f * Mathf.PI * phase);
                if (isU) m00 = 1f + d;
                else m11 = 1f + d;
            }
            else if (t.Equals("OT_Jitter", System.StringComparison.OrdinalIgnoreCase))
            {
                // Static bake: phase-scaled amplitude (no random). Live jitter → P6.3.
                d = amp * phase;
                if (isU) m20 = d;
                else m21 = d;
            }
            else // OT_Pan
            {
                d = amp * Mathf.Sin(2f * Mathf.PI * frac + 2f * Mathf.PI * phase);
                if (isU) m20 = d;
                else m21 = d;
            }
        }

        /// <summary>UT2 FRotationMatrix (Pitch/Yaw/Roll) — 2D texgen uses columns 0–1 / rows 0–2.</summary>
        static void RotationMatrix(
            int pitch, int yaw, int roll,
            out float m00, out float m01, out float m10, out float m11, out float m20, out float m21)
        {
            float sr = SinTab(roll), sp = SinTab(pitch), sy = SinTab(yaw);
            float cr = CosTab(roll), cp = CosTab(pitch), cy = CosTab(yaw);
            m00 = cp * cy;
            m01 = cp * sy;
            m10 = sr * sp * cy - cr * sy;
            m11 = sr * sp * sy + cr * cy;
            m20 = -(cr * sp * cy + sr * sy);
            m21 = cy * sr - cr * sp * sy;
        }

        static float SinTab(int i) => Mathf.Sin(i * (Mathf.PI * 2f / 65536f));
        static float CosTab(int i) => Mathf.Cos(i * (Mathf.PI * 2f / 65536f));

        /// <summary>UT2: M = T(-du,-dv) * M * T(du,dv) when UOffset/VOffset set.</summary>
        static void ApplyUvPivot(
            ref float m00, ref float m01, ref float m10, ref float m11, ref float m20, ref float m21,
            float uOffset, float vOffset, int uSize, int vSize)
        {
            if (uOffset == 0f && vOffset == 0f) return;
            float du = uSize > 0 ? uOffset / uSize : 0f;
            float dv = vSize > 0 ? vOffset / vSize : 0f;
            // M = M * T(du,dv) — translation adds when upper 2x2 maps (pitch≈0).
            m20 += du;
            m21 += dv;
            // M = T(-du,-dv) * M
            MulLeftTranslation(ref m00, ref m01, ref m10, ref m11, ref m20, ref m21, -du, -dv);
        }

        /// <summary>result = T(tx,ty) * M (UE FMatrix multiply, translation in row 2).</summary>
        static void MulLeftTranslation(
            ref float m00, ref float m01, ref float m10, ref float m11, ref float m20, ref float m21,
            float tx, float ty)
        {
            // T = identity + m20=tx, m21=ty. T*M:
            m20 = tx * m00 + ty * m10 + m20;
            m21 = tx * m01 + ty * m11 + m21;
        }

        static float ModRange(float v, float max)
        {
            if (max <= 0f) return v;
            float r = v % max;
            return r < 0f ? r + max : r;
        }

        static Color32 SampleBilinearWrap(Color32[] px, int w, int h, float u, float v)
        {
            u -= Mathf.Floor(u);
            v -= Mathf.Floor(v);
            float x = u * w - 0.5f;
            float y = v * h - 0.5f;
            int x0 = Mathf.FloorToInt(x);
            int y0 = Mathf.FloorToInt(y);
            float fx = x - x0;
            float fy = y - y0;
            int x1 = x0 + 1;
            int y1 = y0 + 1;
            x0 = ((x0 % w) + w) % w;
            x1 = ((x1 % w) + w) % w;
            y0 = ((y0 % h) + h) % h;
            y1 = ((y1 % h) + h) % h;
            Color c00 = px[y0 * w + x0];
            Color c10 = px[y0 * w + x1];
            Color c01 = px[y1 * w + x0];
            Color c11 = px[y1 * w + x1];
            Color c = Color.Lerp(Color.Lerp(c00, c10, fx), Color.Lerp(c01, c11, fx), fy);
            return c;
        }

        public static Texture2D CopyReadable(Texture src)
        {
            if (src == null) return null;
            var t = ReadPixels(src);
            t.name = src.name + "_copy";
            t.Apply(false, false);
            return t;
        }

        static Texture2D ReadPixels(Texture src)
        {
            // Keep texel bytes in the same space as Art PNG / D3D combiner fetches.
            // Linear RT would sRGB→linear before CO_Multiply and crush water (ocean011×ocean011).
            if (src is Texture2D t2d && t2d.isReadable)
            {
                var copy = new Texture2D(t2d.width, t2d.height, TextureFormat.RGBA32, false, false);
                copy.SetPixels32(t2d.GetPixels32());
                copy.Apply(false, false);
                return copy;
            }

            int w = src.width;
            int h = src.height;
            var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32,
                RenderTextureReadWrite.sRGB);
            var prev = RenderTexture.active;
            Graphics.Blit(src, rt);
            RenderTexture.active = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false, false);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tex.Apply(false, false);
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
            return tex;
        }

        static Texture2D Resample(Texture2D src, int w, int h)
        {
            var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32,
                RenderTextureReadWrite.sRGB);
            var prev = RenderTexture.active;
            Graphics.Blit(src, rt);
            RenderTexture.active = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false, false);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tex.Apply(false, false);
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
            Object.DestroyImmediate(src);
            return tex;
        }
    }
}
