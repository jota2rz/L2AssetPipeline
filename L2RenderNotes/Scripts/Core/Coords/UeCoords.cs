namespace L2.Core.Coords
{
    /// <summary>
    /// UE2 ↔ Unity axis/unit helpers (meters, Y-up). Mirror of pipeline <c>L2.Core.Coords.UeCoords</c>.
    /// </summary>
    public static class UeCoords
    {
        public const float UnrealUnitToMeter = 0.01f;
        public const float MeterToUnrealUnit = 100f;
        public const float RotatorUnitsPerTurn = 65536f;

        public static UnityEngine.Vector3 PositionToUnityMeters(float x, float y, float z) =>
            new UnityEngine.Vector3(-x, z, y) * UnrealUnitToMeter;

        public static UnityEngine.Vector3 DirectionToUnity(float x, float y, float z) =>
            new UnityEngine.Vector3(-x, z, y);

        /// <summary>
        /// Unity Y-up meters (X-mirrored) → UE2 Z-up cm for protocol / geodata lookups.
        /// </summary>
        public static UnityEngine.Vector3 PositionToUnrealUnits(float x, float y, float z) =>
            new UnityEngine.Vector3(-x, z, y) * MeterToUnrealUnit;

        public static UnityEngine.Vector3 DirectionToUnreal(float x, float y, float z) =>
            new UnityEngine.Vector3(-x, z, y);

        /// <summary>
        /// UE FRotator → Unity quaternion for meshes already Y↔Z converted at export.
        /// </summary>
        public static UnityEngine.Quaternion RotatorToUnityQuaternion(int pitch, int yaw, int roll)
        {
            BuildRotationMatrix(pitch, yaw, roll, out float[,] m);
            TransformUe(m, 0f, 1f, 0f, out float jx, out float jy, out float jz);
            TransformUe(m, 0f, 0f, 1f, out float kx, out float ky, out float kz);

            UnityEngine.Vector3 forward = DirectionToUnity(jx, jy, jz);
            UnityEngine.Vector3 up = DirectionToUnity(kx, ky, kz);
            if (forward.sqrMagnitude < 1e-8f)
                return UnityEngine.Quaternion.identity;

            return UnityEngine.Quaternion.LookRotation(forward.normalized, up.normalized);
        }

        private static void BuildRotationMatrix(int pitch, int yaw, int roll, out float[,] m)
        {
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

        private static float SinTab(int i) =>
            UnityEngine.Mathf.Sin(i * (UnityEngine.Mathf.PI * 2f / RotatorUnitsPerTurn));

        private static float CosTab(int i) =>
            UnityEngine.Mathf.Cos(i * (UnityEngine.Mathf.PI * 2f / RotatorUnitsPerTurn));
    }
}
