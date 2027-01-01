using UnityEngine;

namespace Project.Core.Debugging
{
    /// <summary>
    /// 實機 3D 幾何除錯指令緩衝區
    /// </summary>
    public static class RuntimeDebugDraw
    {
        /// <summary>
        /// 3D 線段指令
        /// </summary>
        public struct LineCommand
        {
            public Vector3 Start;   // 世界空間起點
            public Vector3 End;     // 世界空間終點
            public Color Color;     // 線條顏色
            public float ExpireTime;// 過期時間戳（以不受慢動作影響的 Time.unscaledTime 計算）
        }

        /// <summary>
        /// 水平 XZ 扇形柱體指令
        /// </summary>
        public struct SectorCommand
        {
            public Vector3 Origin;      // 扇形圓心底面座標
            public Vector3 ForwardXZ;   // 已正規化且壓平至水平面的基準朝向
            public float Radius;        // 扇形半徑
            public float HalfAngleDeg;  // 扇形半夾角
            public float Height;        // 垂直拉伸高度
            public Color Color;         // 線框顏色
            public float ExpireTime;    // 過期時間戳
        }

        /// <summary>
        /// 水平 XZ 圓柱體指令
        /// </summary>
        public struct CircleCommand
        {
            public Vector3 Center;  // 圓柱底面中心世界座標
            public float Radius;    // 圓柱半徑
            public float Height;    // 圓柱高度
            public Color Color;     // 線框顏色
            public float ExpireTime;// 過期時間戳
        }

        /// <summary>
        /// 3D 線框球體指令
        /// </summary>
        public struct SphereCommand
        {
            public Vector3 Center;  // 球心世界座標
            public float Radius;    // 球體半徑
            public Color Color;     // 線框顏色
            public float ExpireTime;// 過期時間戳
        }

        // 同時可容納的最大指令數量上限
        private const int MaxLines = 1024;
        private const int MaxSectors = 64;
        private const int MaxCircles = 64;
        private const int MaxSpheres = 64;
        
        // F2 實機繪製總開關（由 RuntimeDebugDrawerRenderer 控制）
        public static bool IsEnabled {get; set;}

        // 啟動時一次性預分配固定長度的緩衝陣列，戰鬥中只覆寫陣列元素
        public static readonly LineCommand[] Lines = new LineCommand[MaxLines];
        public static readonly SectorCommand[] Sectors = new SectorCommand[MaxSectors];
        public static readonly CircleCommand[] Circles = new CircleCommand[MaxCircles];
        public static readonly SphereCommand[] Spheres = new SphereCommand[MaxSpheres];

        // 記錄各緩衝陣列中「目前有效」的指令數量
        public static int LineCount {get; private set;}
        public static int SectorCount {get; private set;}
        public static int CircleCount {get; private set;}
        public static int SphereCount {get; private set;}

        /// <summary>
        /// 推送一條 3D 線段繪製指令
        /// </summary>
        public static void DrawLine(Vector3 start, Vector3 end, Color color, float duration = 0.2f)
        {
            if(!IsEnabled || LineCount >= MaxLines) return;

            Lines[LineCount++] = new LineCommand
            {
                Start = start,
                End = end,
                Color = color,
                // 使用 unscaledTime：確保卡肉或慢動作期間，除錯框仍照真實秒數自然消散
                ExpireTime = Time.unscaledTime + duration
            };
        }

        /// <summary>
        /// 推送一個帶垂直高度的 XZ 水平扇形柱體指令
        /// </summary>
        public static void DrawSectorXZ(
            Vector3 origin,
            Vector3 forward,
            float radius,
            float halfAngleDeg,
            float height,
            Color color,
            float duration = 0.25f
        )
        {
            if(!IsEnabled || SectorCount >= MaxSectors) return;

            forward.y = 0f;                         // 將朝向投影到 XZ 水平面（清除上下俯仰分量）
            float sqrLen = forward.sqrMagnitude;    // 先算長度平方，避免無意義的開根號並檢測是否為零向量
        
            forward = sqrLen > 0.0001f ? forward / Mathf.Sqrt(sqrLen) : Vector3.forward;

            Sectors[SectorCount++] = new SectorCommand
            {
                Origin = origin,
                ForwardXZ = forward,
                Radius = radius,
                HalfAngleDeg = halfAngleDeg,
                Height = height,
                Color = color,
                ExpireTime = Time.unscaledTime + duration
            };
        }

        /// <summary>
        /// 推送一個 XZ 水平圓柱體繪製指令
        /// </summary>
        public static void DrawCylinderXZ(
            Vector3 center,
            float radius,
            float height,
            Color color,
            float duration = 0.25f
        )
        {
            if(!IsEnabled || CircleCount >= MaxCircles) return;

            Circles[CircleCount++] = new CircleCommand
            {
                Center = center,
                Radius = radius,
                Height = height,
                Color = color,
                ExpireTime = Time.unscaledTime + duration
            };
        }

        /// <summary>
        /// 推送一個 3D 線框球體繪製指令
        /// </summary>
        public static void DrawWireSphere(Vector3 center, float radius, Color color, float duration = 0.25f)
        {
            if(!IsEnabled || SphereCount >= MaxSpheres) return;
            Spheres[SphereCount++] = new SphereCommand
            {
                Center = center,
                Radius = radius,
                Color = color,
                ExpireTime = Time.unscaledTime + duration
            };
        }

        /// <summary>
        /// 清除所有已超過存活時間的繪製指令
        /// 保證有效區間內各數值都是有效的
        /// </summary>
        public static void PruneExpired(float nowUnscaledTime)
        {
            for(int i = LineCount - 1; i>=0; i--)
            {
                if(nowUnscaledTime >= Lines[i].ExpireTime)
                {
                    Lines[i] = Lines[--LineCount];
                }
            }

            for(int i = SectorCount - 1; i>=0; i--)
            {
                if(nowUnscaledTime >= Sectors[i].ExpireTime)
                {
                    Sectors[i] = Sectors[--SectorCount];
                }
            }

            for(int i = CircleCount - 1; i>=0; i--)
            {
                if(nowUnscaledTime >= Circles[i].ExpireTime)
                {
                    Circles[i] = Circles[--CircleCount];
                }
            }

            for(int i = SphereCount - 1; i>=0; i--)
            {
                if(nowUnscaledTime >= Spheres[i].ExpireTime)
                {
                    Spheres[i] = Spheres[--SphereCount];
                }
            }
        }

        /// <summary>
        /// 一鍵清空所有待繪製指令
        /// </summary>
        public static void ClearAll()
        {
            LineCount = 0;
            SectorCount = 0;
            CircleCount = 0;
            SphereCount = 0;
        }
    }
}