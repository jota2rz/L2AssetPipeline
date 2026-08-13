namespace L2.Core.Coords;

/// <summary>
/// Canonical UE2 ↔ Unity / glTF unit and axis conventions for the L2 pipeline.
/// All authored Unity assets (static meshes, skeletal, maps) use meters.
/// Server / protocol positions stay in Unreal Units (cm); convert at the networking boundary.
/// </summary>
public static class UeCoords
{
    /// <summary>UE Unreal Unit (cm) → Unity / glTF meters. Matches UModel ExportGLTF Scale(0.01).</summary>
    public const float UnrealUnitToMeter = 0.01f;

    /// <summary>Unity / glTF meters → UE Unreal Units (cm). Use when sending positions to the server.</summary>
    public const float MeterToUnrealUnit = 100f;

    /// <summary>UE Rotator units per full turn (65536 = 360°).</summary>
    public const float RotatorUnitsPerTurn = 65536f;

    /// <summary>
    /// UE2 left-handed Z-up position → Unity Y-up meters with X mirror:
    /// (X, Y, Z) → (−X, Z, Y) * 0.01.
    /// X is negated so map left/right matches the Interlude client (FIX-P3-01-18).
    /// Use for scene JSON / runtime actor placement (not raw GLB file bytes).
    /// </summary>
    public static void PositionToUnityMeters(float x, float y, float z, out float ux, out float uy, out float uz)
    {
        ux = -x * UnrealUnitToMeter;
        uy = z * UnrealUnitToMeter;
        uz = y * UnrealUnitToMeter;
    }

    /// <summary>
    /// Direction / normal (no scale): (X, Y, Z) → (−X, Z, Y), matching placement X mirror.
    /// </summary>
    public static void DirectionToUnity(float x, float y, float z, out float ux, out float uy, out float uz)
    {
        ux = -x;
        uy = z;
        uz = y;
    }

    /// <summary>
    /// UE → glTF file meters for Unity glTFast.
    /// File stores (X, Z, Y)*0.01 (no baked −X). glTFast's <c>GltfToUnityFloat3 (−X,Y,Z)</c>
    /// then yields the same (−X, Z, Y)*0.01 as <see cref="PositionToUnityMeters"/>.
    /// </summary>
    public static void PositionToGltfMeters(float x, float y, float z, out float gx, out float gy, out float gz)
    {
        gx = x * UnrealUnitToMeter;
        gy = z * UnrealUnitToMeter;
        gz = y * UnrealUnitToMeter;
    }

    /// <summary>
    /// Direction / normal for glTF file bytes (Y↔Z, no baked −X), matching <see cref="PositionToGltfMeters"/>.
    /// glTFast applies −X on import so Unity normals match <see cref="DirectionToUnity"/>.
    /// </summary>
    public static void DirectionToGltf(float x, float y, float z, out float gx, out float gy, out float gz)
    {
        gx = x;
        gy = z;
        gz = y;
    }

    /// <summary>
    /// Reverse each triangle (swap 2nd/3rd index). Not required for the current
    /// <see cref="PositionToGltfMeters"/> path (no baked −X; glTFast −X + index remap
    /// preserve UE winding). Kept for callers that need an explicit flip (e.g. CSG_Subtract).
    /// </summary>
    public static void ReverseTriangleWinding(IList<ushort> indices)
    {
        for (int i = 0; i + 2 < indices.Count; i += 3)
            (indices[i + 1], indices[i + 2]) = (indices[i + 2], indices[i + 1]);
    }

    /// <inheritdoc cref="ReverseTriangleWinding(IList{ushort})"/>
    public static void ReverseTriangleWinding(IList<int> indices)
    {
        for (int i = 0; i + 2 < indices.Count; i += 3)
            (indices[i + 1], indices[i + 2]) = (indices[i + 2], indices[i + 1]);
    }

    /// <summary>
    /// Unity Y-up meters (X-mirrored) → UE2 Z-up cm: (−X, Y, Z)_unity → (X, Z, Y)_ue * 100.
    /// </summary>
    public static void PositionToUnrealUnits(float x, float y, float z, out float ueX, out float ueY, out float ueZ)
    {
        ueX = -x * MeterToUnrealUnit;
        ueY = z * MeterToUnrealUnit;
        ueZ = y * MeterToUnrealUnit;
    }

    /// <summary>
    /// UE FRotator (Pitch,Yaw,Roll in 65536-circle units) → Unity quaternion for meshes
    /// already converted with <see cref="DirectionToUnity"/> / <see cref="PositionToUnityMeters"/>.
    /// Builds UE <c>FRotationMatrix</c>, transforms basis vectors with UE row-vector multiply,
    /// then Y↔Z into Unity axes (forward = image of UE+Y, up = image of UE+Z).
    /// </summary>
    public static void RotatorToUnityQuaternion(
        int pitch, int yaw, int roll,
        out float qx, out float qy, out float qz, out float qw)
    {
        BuildRotationMatrix(pitch, yaw, roll, out float[,] m);

        // UE: Out_j = sum_i In_i * M[i][j]
        TransformUe(m, 0f, 1f, 0f, out float jx, out float jy, out float jz);
        TransformUe(m, 0f, 0f, 1f, out float kx, out float ky, out float kz);

        // Identity maps UE+Y → Unity forward (+Z), UE+Z → Unity up (+Y); X mirrored.
        DirectionToUnity(jx, jy, jz, out float fwdX, out float fwdY, out float fwdZ);
        DirectionToUnity(kx, ky, kz, out float upX, out float upY, out float upZ);
        LookRotationToQuaternion(fwdX, fwdY, fwdZ, upX, upY, upZ, out qx, out qy, out qz, out qw);
    }

    /// <summary>
    /// Same as <see cref="RotatorToUnityQuaternion"/> expressed as Unity Euler degrees (XYZ / pitch-yaw-roll order).
    /// Prefer the quaternion when applying transforms — Euler is for JSON inspection only.
    /// </summary>
    public static void RotatorToUnityEulerDegrees(
        int pitch, int yaw, int roll,
        out float ex, out float ey, out float ez)
    {
        RotatorToUnityQuaternion(pitch, yaw, roll, out float qx, out float qy, out float qz, out float qw);
        QuaternionToEulerDegrees(qx, qy, qz, qw, out ex, out ey, out ez);
    }

    private static void BuildRotationMatrix(int pitch, int yaw, int roll, out float[,] m)
    {
        // Port of FRotationMatrix (UnMath.h) using continuous Sin/Cos of rotator units.
        float sr = SinTab(roll), sp = SinTab(pitch), sy = SinTab(yaw);
        float cr = CosTab(roll), cp = CosTab(pitch), cy = CosTab(yaw);

        m = new float[3, 3];
        m[0, 0] = cp * cy;
        m[0, 1] = cp * sy;
        m[0, 2] = sp;

        m[1, 0] = sr * sp * cy - cr * sy;
        m[1, 1] = sr * sp * sy + cr * cy;
        m[1, 2] = -sr * cp;

        m[2, 0] = -(cr * sp * cy + sr * sy);
        m[2, 1] = cy * sr - cr * sp * sy;
        m[2, 2] = cr * cp;
    }

    private static void TransformUe(float[,] m, float x, float y, float z, out float ox, out float oy, out float oz)
    {
        ox = x * m[0, 0] + y * m[1, 0] + z * m[2, 0];
        oy = x * m[0, 1] + y * m[1, 1] + z * m[2, 1];
        oz = x * m[0, 2] + y * m[1, 2] + z * m[2, 2];
    }

    private static float SinTab(int i) => MathF.Sin(i * (MathF.PI * 2f / RotatorUnitsPerTurn));

    private static float CosTab(int i) => MathF.Cos(i * (MathF.PI * 2f / RotatorUnitsPerTurn));

    /// <summary>Unity-style LookRotation (left-handed): forward + upwards → quaternion.</summary>
    private static void LookRotationToQuaternion(
        float fx, float fy, float fz,
        float ux, float uy, float uz,
        out float qx, out float qy, out float qz, out float qw)
    {
        Normalize(ref fx, ref fy, ref fz);
        // right = normalize(cross(up, forward))
        Cross(ux, uy, uz, fx, fy, fz, out float rx, out float ry, out float rz);
        Normalize(ref rx, ref ry, ref rz);
        // up = cross(forward, right)
        Cross(fx, fy, fz, rx, ry, rz, out ux, out uy, out uz);

        // Columns: right, up, forward
        float m00 = rx, m01 = ux, m02 = fx;
        float m10 = ry, m11 = uy, m12 = fy;
        float m20 = rz, m21 = uz, m22 = fz;

        float trace = m00 + m11 + m22;
        if (trace > 0f)
        {
            float s = MathF.Sqrt(trace + 1f) * 2f;
            qw = 0.25f * s;
            qx = (m21 - m12) / s;
            qy = (m02 - m20) / s;
            qz = (m10 - m01) / s;
        }
        else if (m00 > m11 && m00 > m22)
        {
            float s = MathF.Sqrt(1f + m00 - m11 - m22) * 2f;
            qw = (m21 - m12) / s;
            qx = 0.25f * s;
            qy = (m01 + m10) / s;
            qz = (m02 + m20) / s;
        }
        else if (m11 > m22)
        {
            float s = MathF.Sqrt(1f + m11 - m00 - m22) * 2f;
            qw = (m02 - m20) / s;
            qx = (m01 + m10) / s;
            qy = 0.25f * s;
            qz = (m12 + m21) / s;
        }
        else
        {
            float s = MathF.Sqrt(1f + m22 - m00 - m11) * 2f;
            qw = (m10 - m01) / s;
            qx = (m02 + m20) / s;
            qy = (m12 + m21) / s;
            qz = 0.25f * s;
        }

        float len = MathF.Sqrt(qx * qx + qy * qy + qz * qz + qw * qw);
        if (len > 1e-8f)
        {
            qx /= len;
            qy /= len;
            qz /= len;
            qw /= len;
        }
    }

    private static void Cross(float ax, float ay, float az, float bx, float by, float bz,
        out float x, out float y, out float z)
    {
        x = ay * bz - az * by;
        y = az * bx - ax * bz;
        z = ax * by - ay * bx;
    }

    private static void Normalize(ref float x, ref float y, ref float z)
    {
        float len = MathF.Sqrt(x * x + y * y + z * z);
        if (len < 1e-8f)
        {
            x = 0f;
            y = 0f;
            z = 0f;
            return;
        }

        x /= len;
        y /= len;
        z /= len;
    }

    private static void QuaternionToEulerDegrees(
        float qx, float qy, float qz, float qw,
        out float ex, out float ey, out float ez)
    {
        // Unity-style (ZXY / pitch-x, yaw-y, roll-z) via quaternion — match Quaternion.eulerAngles.
        float sinrCosp = 2f * (qw * qx + qy * qz);
        float cosrCosp = 1f - 2f * (qx * qx + qy * qy);
        ex = MathF.Atan2(sinrCosp, cosrCosp) * (180f / MathF.PI);

        float sinp = 2f * (qw * qy - qz * qx);
        if (MathF.Abs(sinp) >= 1f)
            ey = sinp > 0f ? 90f : -90f;
        else
            ey = MathF.Asin(sinp) * (180f / MathF.PI);

        float sinyCosp = 2f * (qw * qz + qx * qy);
        float cosyCosp = 1f - 2f * (qy * qy + qz * qz);
        ez = MathF.Atan2(sinyCosp, cosyCosp) * (180f / MathF.PI);
    }
}
