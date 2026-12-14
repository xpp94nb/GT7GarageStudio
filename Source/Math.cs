using System;

namespace GT7Freecam
{
    public struct V3
    {
        public float X, Y, Z;

        public V3(float x, float y, float z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public float Length
        {
            get { return (float)Math.Sqrt((double)X * X + (double)Y * Y + (double)Z * Z); }
        }

        public V3 Normalized
        {
            get
            {
                float length = Length;
                return length > 0.0000001F && !Single.IsInfinity(length) ? this / length : new V3();
            }
        }

        public static V3 operator +(V3 a, V3 b) { return new V3(a.X + b.X, a.Y + b.Y, a.Z + b.Z); }
        public static V3 operator -(V3 a, V3 b) { return new V3(a.X - b.X, a.Y - b.Y, a.Z - b.Z); }
        public static V3 operator -(V3 value) { return new V3(-value.X, -value.Y, -value.Z); }
        public static V3 operator *(V3 value, float scale) { return new V3(value.X * scale, value.Y * scale, value.Z * scale); }
        public static V3 operator *(float scale, V3 value) { return value * scale; }
        public static V3 operator /(V3 value, float scale) { return new V3(value.X / scale, value.Y / scale, value.Z / scale); }

        public static float Dot(V3 a, V3 b) { return a.X * b.X + a.Y * b.Y + a.Z * b.Z; }
        public float Dot(V3 other) { return Dot(this, other); }

        public static V3 Cross(V3 a, V3 b)
        {
            return new V3(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
        }

        public V3 Cross(V3 other) { return Cross(this, other); }

        // Rodrigues rotation. Positive angles follow the right-hand rule.
        public static V3 RotateAxisAngle(V3 value, V3 axis, float angleRadians)
        {
            V3 unit = axis.Normalized;
            if (unit.Length < 0.5F) return value;
            float cosine = (float)Math.Cos(angleRadians);
            float sine = (float)Math.Sin(angleRadians);
            return value * cosine + Cross(unit, value) * sine + unit * (Dot(unit, value) * (1F - cosine));
        }

        public V3 RotateAxisAngle(V3 axis, float angleRadians)
        {
            return RotateAxisAngle(this, axis, angleRadians);
        }
    }

    public struct Pose
    {
        public V3 Eye, Target, Up;
        public float Fov;
    }
}
