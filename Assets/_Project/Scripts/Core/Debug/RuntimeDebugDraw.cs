using UnityEngine;

namespace Project.Core.Debugging
{
    /// <summary>
    /// 跨層 0 GC 實機幾何除錯指令緩衝區（屬於 Project.Core）。
    /// Simulation 與 View 皆可呼叫此處 API 推送扇形、圓形、球體與線段；
    /// 當 IsEnabled == false（未按 F2 開啟）時直接 O(1) 返回，正常遊玩零開銷。
    /// </summary>
    public static class RuntimeDebugDraw
    {
        // 【線段繪製指令】使用值型別 struct 搭配陣列存放，避免在 Heap 配置記憶體
        public struct LineCommand
        {
            public Vector3 Start;
            public Vector3 End;
            public Color Color;
            public float ExpireTime;
        }

        // 【XZ 扇形柱體指令】用於繪製近戰普攻、掃腿等「水平扇形＋垂直高度」的 3D 攻擊判定區
        public struct SectorCommand
        {
            public Vector3 Origin;
            public Vector3 ForwardXZ;
            public float Radius;
            public float HalfAngleDeg;
            public float Height;
            public Color Color;
            public float ExpireTime;
        }

        // 【XZ 圓柱體指令】用於繪製震地、旋風踢 AoE 或角色受擊判定圓柱
        public struct CircleCommand
        {
            public Vector3 Center;
            public float Radius;
            public float Height;
            public Color Color;
            public float ExpireTime;
        }

        // 【3D 線框球指令】用於繪製瞬移或飛踢的 CapsuleCast 防穿牆檢測球
        public struct SphereCommand
        {
            public Vector3 Center;
            public float Radius;
            public Color Color;
            public float ExpireTime;
        }

        // 同時可容納的最大指令數量上限
        private const int MaxLines = 1024;
        private const int MaxSectors = 64;
        private const int MaxCircles = 64;
        private const int MaxSpheres = 64;
        
        // F2 實機繪製總開關（由 RuntimeDebugDrawerRenderer 控制）
        public static bool IsEnable {get; set;}

        // 啟動時一次性預分配固定長度的緩衝陣列，戰鬥中只覆寫陣列元素，絕不 new 或擴容（0 GC）
        public static readonly LineCommand[] Lines = new LineCommand[MaxLines];
        public static readonly SectorCommand[] Sectors = new SectorCommand[MaxSectors];
        public static readonly CircleCommand[] CireCles = new CircleCommand[MaxCircles];
        public static readonly SphereCommand[] Spheres = new SphereCommand[MaxSpheres];

        // 記錄各緩衝陣列中「目前有效」的指令數量（外部只能讀，僅允許本類別內部增減）
        public static int LineCount {get; private set;}
        public static int SectorCount {get; private set;}
        public static int CirecleCount {get; private set;}
        public static int SphereCount {get; private set;}

        /// <summary>
        /// 繪製 3D 線段（Motion Warping 吸附線、掩體擋飛彈 Linecast 射線）
        /// </summary>
        public static void DrawLine(Vector3 start, Vector3 end, Color color, float duration = 0.2f)
        {
            if(!IsEnable || LineCount >= MaxLines) return;

            Lines[LineCount++] = new LineCommand
            {
                Start = start,
                End = end,
                Color = color,
                ExpireTime = Time.unscaledTime + duration
            };
        }

        /// <summary>
        /// 繪製 XZ 扇形 + Y 高度柱體（拳腳扇形判定、烈風掃踢判定區）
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
            if(!IsEnable || SectorCount >= MaxSectors) return; // 未開啟 F2 或扇形陣列已滿直接返回

            forward.y = 0f;                         // 將朝向投影到 XZ 水平面（清除上下俯仰分量）
            float sqrLen = forward.sqrMagnitude;    // 先算長度平方，避免無意義的開根號並檢測是否為零向量
            // 若長度夠大則手動除以長度變成單位向量；若幾乎為零則保底使用世界正前方 (+Z)，防止除以 0 產生 NaN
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
        /// 繪製 XZ 圓柱體（震地、旋風連環踢 AoE、受擊圓柱）
        /// </summary>
        public static void DrawCylinderXZ(
            Vector3 center,
            float radius,
            float height,
            Color color,
            float duration = 0.25f
        )
        {
            if(!IsEnable || CirecleCount >= MaxCircles) return;
            CireCles[CirecleCount++] = new CircleCommand
            {
                Center = center,
                Radius = radius,
                Height = height,
                Color = color,
                ExpireTime = Time.unscaledTime + duration
            };
        }

        /// <summary>
        /// 繪製 3D 線框球（瞬移／飛踢 CapsuleCast 防穿牆落點檢核球）
        /// </summary>
        public static void DrawWireSphere(Vector3 center, float radius, Color color, float duration = 0.25f)
        {
            if(!IsEnable || SphereCount >= MaxSpheres) return;
            Spheres[SphereCount++] = new SphereCommand
            {
                Center = center,
                Radius = radius,
                Color = color,
                ExpireTime = Time.unscaledTime + duration
            };
        }

        /// <summary>
        /// 由表現層每幀末尾呼叫，使用 Swap-Remove 清除過期指令（0 GC）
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

            for(int i = CirecleCount - 1; i>=0; i--)
            {
                if(nowUnscaledTime >= CireCles[i].ExpireTime)
                {
                    CireCles[i] = CireCles[--CirecleCount];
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
        /// 一鍵清空所有待繪製指令（按 F2 關閉或切換場景時呼叫）
        /// </summary>
        public static void ClearAll()
        {
            LineCount = 0;
            SectorCount = 0;
            CirecleCount = 0;
            SphereCount = 0;
        }
    }
}