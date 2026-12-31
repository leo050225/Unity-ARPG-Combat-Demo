using Project.Core.Debugging;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;

namespace Project.View.Debuggubg
{
    /// <summary>
    /// F2 實機幾何除錯線框繪製器
    /// </summary>
    public sealed class RuntimeDebugDrawerRenderer : MonoBehaviour
    {
        private const int ArcSegments = 24; // 圓弧與圓形的線段細分數

        [Header("啟動時預設開啟 F2 可視化")]
        [SerializeField] private bool enableOnStart = false;

        private Material _lineMaterial;

        private void Awake() 
        {
            CreateLineMaterial();
            RuntimeDebugDraw.IsEnabled = enableOnStart;
        }

        /// <summary>
        /// 啟用時向 URP 註冊「每台攝影機渲染結束後」的回呼掛鉤
        /// </summary>
        private void OnEnable() 
        {
            RenderPipelineManager.endCameraRendering += OnEndCameraRandering;
        }

        /// <summary>
        /// 停用或切場景卸載時解除 URP 渲染回呼
        /// 並清空所有殘留幾何命令
        /// </summary>
        private void OnDisable() 
        {
            RenderPipelineManager.endCameraRendering -= OnEndCameraRandering;
            RuntimeDebugDraw.ClearAll();
        }

        /// <summary>
        /// 銷毀時顯式釋放帶有 HideAndDontSave 旗標的執行期材質
        /// </summary>
        private void OnDestroy() 
        {
            if(_lineMaterial != null)
            {
                Destroy(_lineMaterial);
                _lineMaterial = null;
            }
        }

        /// <summary>
        /// 監聽 F2 功能鍵動態切換除錯線框開關；關閉瞬間立刻清空緩衝避免舊圖元殘留在陣列中
        /// </summary>
        private void Update() 
        {
            Keyboard kb = Keyboard.current;
            if(kb != null && kb.f2Key.wasPressedThisFrame)
            {
                RuntimeDebugDraw.IsEnabled = !RuntimeDebugDraw.IsEnabled;
                enableOnStart = !enableOnStart;
                Debug.Log($"[F2 DebugDraw] {(RuntimeDebugDraw.IsEnabled ? "已開啟" : "已關閉")}");
                if(!RuntimeDebugDraw.IsEnabled)
                {
                    RuntimeDebugDraw.ClearAll();
                }
            }
        }

        /// <summary>
        /// 於每渲染幀末段以真實時間（Time.unscaledTime）清理所有已逾期的幾何指令，
        /// 確保慢動作或暫停狀態下除錯框仍按真實秒數自然消失
        /// </summary>
        private void LateUpdate() 
        {
            if(RuntimeDebugDraw.IsEnabled)
            {
                RuntimeDebugDraw.PruneExpired(Time.unscaledTime);
            }
        }

        /// <summary>
        /// URP 每渲染完一台攝影機的畫面後都會自動觸發此回呼，我們趁機將 3D 線框疊畫到畫面上
        /// </summary>
        private void OnEndCameraRandering(ScriptableRenderContext context, UnityEngine.Camera cam)
        {
            if(!RuntimeDebugDraw.IsEnabled || _lineMaterial == null) return;   
            // 只在「遊戲視窗（Game）」與「場景編輯視窗（SceneView）」繪製，避開反射探針、預覽視窗等雜項相機
            if(cam.cameraType != CameraType.Game && cam.cameraType != CameraType.SceneView) return;

            // 緩衝區無指令 直接返回
            int total = RuntimeDebugDraw.LineCount + RuntimeDebugDraw.SectorCount + 
                        RuntimeDebugDraw.CircleCount + RuntimeDebugDraw.SphereCount;
            if(total == 0) return;

            // 綁定純色線框材質的第 0 個 Pass（呼叫任何 GL 繪圖指令前必須先執行）
            _lineMaterial.SetPass(0);

            GL.PushMatrix();                                // 保存目前的 OpenGL/底層圖形矩陣堆疊，避免污染後續渲染
            GL.LoadProjectionMatrix(cam.projectionMatrix);  // 載入該攝影機的投影矩陣（透視／正交視錐）
            GL.modelview = cam.worldToCameraMatrix;         // 設定模型視圖矩陣為攝影機視角，使後續直接輸入「世界座標」即可繪製
            
            // 開啟單一 GL.LINES 繪製批次：每連續提交 2 個 GL.Vertex 就會由 GPU 自動連成一條直線
            GL.Begin(GL.LINES);

            DrawAllLines();     // 繪製所有 3D 直線段（吸附線、射線檢測等）
            DrawAllSectors();   // 繪製所有 XZ 水平扇形柱體（前向近戰判定框）
            DrawAllCylinders(); // 繪製所有 XZ 水平圓柱體（360° AoE 判定框與殘留柱）
            DrawAllSpheres();   // 繪製所有 3D 線框球體（瞬移／切人防卡牆落點檢測球）

            GL.End();           // 結束線段批次並統一提交給 GPU 繪製
            GL.PopMatrix();     // 還原進入前保存的圖形矩陣堆疊，維持渲染管線狀態乾淨
        }

        /// <summary>
        /// 繪製所有直線指令
        /// </summary>
        private static void DrawAllLines()
        {
            for(int i = 0; i<RuntimeDebugDraw.LineCount; i++)
            {
                ref readonly RuntimeDebugDraw.LineCommand cmd = ref RuntimeDebugDraw.Lines[i];
                GL.Color(cmd.Color);
                GL.Vertex(cmd.Start);
                GL.Vertex(cmd.End);
            }
        }
        
        /// <summary>
        /// // 繪製所有 XZ 扇形柱體指令（頂底兩片扇形＋3 根邊角立柱）
        /// </summary>
        private static void DrawAllSectors()
        {
            for(int i = 0; i<RuntimeDebugDraw.SectorCount; i++)
            {
                ref readonly RuntimeDebugDraw.SectorCommand cmd = ref RuntimeDebugDraw.Sectors[i];
                GL.Color(cmd.Color);

                // 以 Atan2(x, z) 求出 ForwardXZ 相對於世界 +Z 軸的基準方位角，再往左右各展半角得到起訖弧度
                float halfRad = cmd.HalfAngleDeg * Mathf.Deg2Rad;
                float baseAngle = Mathf.Atan2(cmd.ForwardXZ.x, cmd.ForwardXZ.z);
                float startAngle = baseAngle - halfRad;
                float step = halfRad * 2f / ArcSegments;

                Vector3 bottomOrigin = cmd.Origin;
                Vector3 topOrigin = cmd.Origin + new Vector3(0f, cmd.Height, 0f);

                Vector3 firstDir = new Vector3(Mathf.Sin(startAngle), 0f, Mathf.Cos(startAngle)) * cmd.Radius;

                Vector3 lastDir = new Vector3(
                    Mathf.Sin(baseAngle + halfRad), 0f, Mathf.Cos(baseAngle + halfRad)) * cmd.Radius;
                
                // 繪製底面與頂面兩側半徑邊、以及 3 根立柱
                EmitSegment(bottomOrigin, bottomOrigin + firstDir);         // 底面左側半徑邊
                EmitSegment(bottomOrigin, bottomOrigin + lastDir);          // 底面右側半徑邊
                EmitSegment(topOrigin, topOrigin + firstDir);               // 頂面左側半徑邊
                EmitSegment(topOrigin, topOrigin + lastDir);                // 頂面右側半徑邊

                EmitSegment(bottomOrigin, topOrigin);                       // 圓心處的垂直立柱
                EmitSegment(bottomOrigin + firstDir, topOrigin + firstDir); // 左端點的垂直立柱
                EmitSegment(bottomOrigin + lastDir, topOrigin + lastDir);   // 右端點的垂直立柱

                // 繪製底弧與頂弧
                Vector3 prevOffset = firstDir;
                for(int s = 1; s<=ArcSegments; s++)
                {
                    float angle = startAngle + step * s;
                    Vector3 currOffset = new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle)) * cmd.Radius;

                    // 複用同一組相對偏移，同步連出底面與頂面圓弧的一小段直線
                    EmitSegment(bottomOrigin + prevOffset, bottomOrigin + currOffset);
                    EmitSegment(topOrigin + prevOffset, topOrigin + currOffset);

                    prevOffset = currOffset;
                }
            }
        }

        /// <summary>
        /// 繪製所有 XZ 圓柱體指令（底圓＋頂圓＋4 根垂直柱線）
        /// </summary>
        private static void DrawAllCylinders()
        {
            const float twoPi = Mathf.PI * 2f;
            float step = twoPi / ArcSegments;

            for(int i = 0; i<RuntimeDebugDraw.CircleCount; i++)
            {
                ref readonly RuntimeDebugDraw.CircleCommand cmd = ref RuntimeDebugDraw.Circles[i];
                GL.Color(cmd.Color);

                Vector3 bottomCenter = cmd.Center;                                  // 底圓圓心世界座標
                Vector3 topCenter = cmd.Center + new Vector3(0f, cmd.Height, 0f);   // 頂圓圓心世界座標
                Vector3 prevOffset = new Vector3(0f, 0f, cmd.Radius);

                for(int s = 1; s<=ArcSegments; s++)
                {
                    float angle = step * s;
                    Vector3 currOffset = new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle)) * cmd.Radius;
                    EmitSegment(bottomCenter + prevOffset, bottomCenter + currOffset);

                    // 若高度大於極小門檻才補畫頂圓與立柱；<= 0.01f 時僅保留單層地面平面圓
                    if(cmd.Height > 0.01f)
                    {
                        // 複用同一組相對偏移，改加頂圓圓心，畫出頂圓對應的一小段直線
                        EmitSegment(topCenter + prevOffset, topCenter + currOffset);
                        
                        // 每隔 6 格畫 1 根垂直柱線
                        if(s % 6 == 0)
                        {
                            EmitSegment(bottomCenter + currOffset, topCenter + currOffset);
                        }
                    }
                    prevOffset = currOffset;
                }
            }
        }

        /// <summary>
        /// 繪製所有 3D 線框球指令（以 XZ、XY、YZ 三個互相垂直的大圓組成輕量球體）
        /// </summary>
        private static void DrawAllSpheres()
        {
            const float twoPi = Mathf.PI * 2;
            float step = twoPi / ArcSegments;

            for(int i = 0; i<RuntimeDebugDraw.SphereCount; i++)
            {
                ref readonly RuntimeDebugDraw.SphereCommand cmd = ref RuntimeDebugDraw.Spheres[i];
                GL.Color(cmd.Color);

                Vector3 c = cmd.Center;
                float r = cmd.Radius;

                // 起點
                Vector3 prevXZ = new Vector3(0f, 0f, r);
                Vector3 prevXY = new Vector3(0f, r, 0f);
                Vector3 prevYZ = new Vector3(0f, 0f, r);
                
                for(int s = 1; s<=ArcSegments; s++)
                {
                    float a = step * s;
                    float sin = Mathf.Sin(a) * r;
                    float cos = Mathf.Cos(a) * r;

                    // 將哪一軸固定填 0f，該大圓就會貼在另外兩軸構成的平面上
                    Vector3 currXZ = new Vector3(sin, 0f, cos);
                    Vector3 currXY = new Vector3(sin, cos, 0f);
                    Vector3 currYZ = new Vector3(0f, sin, cos);

                    // 加上球心座標 c 平移至世界空間，送出三條直線段（上一個點 → 當前點）
                    EmitSegment(c + prevXZ, c + currXZ);
                    EmitSegment(c + prevXY, c + currXY);
                    EmitSegment(c + prevYZ, c + currYZ);

                    // 終點交棒作為下一段的起點，接力繞完一整圈
                    prevXZ = currXZ;
                    prevXY = currXY;
                    prevYZ = currYZ;
                }
            }
        }

        /// <summary>
        /// 將起點與終點成對送入 GL.LINES 管線
        /// </summary>
        private static void EmitSegment(Vector3 a, Vector3 b)
        {
            GL.Vertex(a);
            GL.Vertex(b);
        }

        /// <summary>
        /// 建立 GL繪圖用材質
        /// </summary>
        private void CreateLineMaterial()
        {
            Shader shader = Shader.Find("Hidden/Internal-Colored");
            if(shader == null)
            {
                Debug.LogError("[RuntimeDebugDrawerRenderer] 找不到 Hidden/Internal-Colored，請確認已加入 Graphics Settings -> Always Included Shaders。");
                return;
            }

            _lineMaterial = new Material(shader)
            {
                hideFlags = HideFlags.HideAndDontSave
            };

            _lineMaterial.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);           // 設定來源混合因子為自身 Alpha（支援半透明線條）
            _lineMaterial.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);   // 設定目標混合因子為 1 - Alpha（標準 Alpha 混合）
            _lineMaterial.SetInt("_Cull", (int)CullMode.Off);                     // 關閉背面剔除，確保任何角度都看得到圖元
            _lineMaterial.SetInt("_ZWrite", 0);                                   // 關閉深度寫入，避免半透明除錯線條互相錯誤遮擋
        }
    }
}