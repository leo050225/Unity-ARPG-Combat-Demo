using Project.Core.Events;
using Project.Simulation.Combat;
using Project.View.Input;
using UnityEngine;

namespace Project.View.Camera
{
    /// <summary>
    /// 防穿牆第三人稱動作攝影機。
    /// 特性：
    /// 1. 未鎖定自由旋轉，Pitch 嚴格鉗制於 -30° ~ +65°。
    /// 2. 鎖定目標時平滑跟隨目標方向，同時維持玩家與目標同框。
    /// 3. 自肩部錨點發射 Physics.SphereCast 偵測 Obstacle / Ground 層防穿牆。
    /// </summary>
    [DefaultExecutionOrder(10)]
    public sealed class ThirdPersonCameraController : MonoBehaviour
    {
        [Header("跟隨與輸入")]
        [SerializeField] private Transform followTarget;// 攝影機跟隨的目標節點
        [SerializeField] private InputMgr inputMgr;     // 動態採樣輸入管理器

        [Header("角度與靈敏度")]
        [SerializeField] private float mouseSensitivity = 0.15f;    // 滑鼠轉動視角靈敏度倍率
        [SerializeField] private float minPitch = -30f;             // 視角轉動仰角 下限
        [SerializeField] private float maxPitch = 65f;              // 視角轉動仰角 上限
        [SerializeField] private float lockOnYawSmoothSpeed = 10f;  // 鏡頭Yaw和Pitch

        [Header("肩部茅點與防穿牆")]
        [SerializeField] private Vector3 pivotOffset = new Vector3(0f, 1.5f, 0f);   // 攝影機中心 相對 角色腳底 世界高度偏移
        [SerializeField] private float defaultDistance = 4.2f;                      // 無遮擋時 攝影機距離茅點的標準長度
        [SerializeField] private float minDistance = 0.8f;                          // 貼牆壓縮距離下限 防止穿模
        [SerializeField] private float collisionRadius = 0.25f;                     // 防穿牆球體半徑
        [SerializeField] private LayerMask collisionLayers;                         // 防穿牆遮罩

        private float _yaw;             // 攝影機 水平偏航角
        private float _pitch = 15f;     // 攝影機 垂直俯仰角
        private float _currentDistance; // 目前 攝影機和錨點間距
        private Vector3 _swapPivotOffset;

        private bool _isLockedOn;               // 是否鎖敵
        private ILockableTarget _lockTarget;    // 鎖定的敵人位置
        private Vector3 _lockTargetFallbackPos; // 鎖定的保底位置 防止未綁定前空座標

        private float _shakeRemaining;
        private float _shakeDuration;
        private float _shakeAmplitude;
        private float _shakeClock;
        
        /// <summary>
        /// 攝影機前方向量在 XZ 水平面上的單位投影
        /// </summary>
        public Vector3 ForwardXZ
        {
            get
            {
                Vector3 f = transform.forward;
                f.y = 0f;
                return f.sqrMagnitude > 0.0001f ? f.normalized : Vector3.forward;
            }
        }

        /// <summary>
        /// 攝影機右方向量在 XZ 水平面上的單位投影
        /// </summary>
        public Vector3 RightXZ
        {
            get
            {
                Vector3 r = transform.right;
                r.y = 0f;
                return r.magnitude > 0.0001f ? r.normalized : Vector3.right;
            }
        }

        private void Awake()
        {
            _currentDistance = defaultDistance;
            // 繼承攝影機場景中預設歐拉角方向 避免play後甩回0度
            _yaw = transform.eulerAngles.y;
        }

        private void OnEnable() {
            // 訂閱 0 GC 事件總線的鎖定目標變更事件
            EventBus.Subscribe<LockOnTargetChangedEvent>(OnLockOnChanged);
        }

        private void OnDisable() {
            EventBus.Unsubscribe<LockOnTargetChangedEvent>(OnLockOnChanged);
        }

        /// <summary>
        /// 由外部（如 PlayerViewController 或鎖定管理器）綁定被鎖定敵人的即時 Transform，
        /// 確保敵人走動或閃現時，鏡頭能即時追蹤其最新位置而非停留在鎖定當下的舊座標。
        /// </summary>
        public void SetLockTarget(ILockableTarget target)
        {
            _lockTarget = target;
        }

        public void SetFollowTarget(Transform newFollowTarget, bool smoothTransition = true)
        {
            if(newFollowTarget == null) return;

            if(smoothTransition && followTarget != null)
            {
                Vector3 currentPivot = followTarget.position + _swapPivotOffset;
                _swapPivotOffset = currentPivot - newFollowTarget.position;
            }
            else
            {
                _swapPivotOffset = Vector3.zero;
            }

            followTarget = newFollowTarget;
        }

        // 收到 TargetLockSystem 廣播的鎖定變更事件時觸發的回調
        private void OnLockOnChanged(LockOnTargetChangedEvent evt)
        {
            // 0代表無鎖定
            _isLockedOn = evt.TargetId != 0;
            // 記錄事件內的目標位置 作為保底追蹤位置
            _lockTargetFallbackPos = evt.TargetPos;
            // 若已解除縒定
            if(!_isLockedOn)
            {
                // 清空敵人位置強引用 避免敵人回收或追蹤舊目標
                _lockTarget = null;
            }
        }
        
        //負責最終鏡頭定位
        private void LateUpdate()
        {
            if(followTarget == null) return;

            if(_swapPivotOffset.sqrMagnitude > 0.0001f)
            {
                _swapPivotOffset = Vector3.Lerp(
                    _swapPivotOffset, Vector3.zero, 1f - Mathf.Exp(-18f * Time.unscaledDeltaTime)
                );
            }
            else
            {
                _swapPivotOffset = Vector3.zero;
            }

            // 計算鏡頭位置 錨點 + 偏移量
            Vector3 pivotPos = followTarget.position + _swapPivotOffset + pivotOffset;

            // 處於鎖敵狀態
            if(_isLockedOn)
            {
                // 優先讀取存活目標的胸口掛點 LockPointPosition，無引用時才退回事件保底座標
                Vector3 targetPos = (_lockTarget != null && _lockTarget.IsAlive)
                    ? _lockTarget.LockPointPosition
                    : _lockTargetFallbackPos;

                Vector3 dir = targetPos - pivotPos;
                // 如果距離太近 跳過旋轉計算 防止LookRotation抖動
                if(dir.sqrMagnitude > 0.01f)
                {
                    // 計算所需的旋轉四元數
                    Quaternion desiredRot = Quaternion.LookRotation(dir.normalized, Vector3.up);
                    // 轉為歐拉角 方便分別提取 水平Yaw 和 垂直Pitch
                    Vector3 desiredEuler = desiredRot.eulerAngles;

                    // Unity中 低頭是正方向 抬頭是負方向
                    // 經過Unity處理 如果角度 > 180代表往上抬頭 需要把360減回去
                    float desiredPitch = desiredEuler.x > 180f ? desiredEuler.x - 360 : desiredEuler.x;

                    float damping = 1f - Mathf.Exp(-lockOnYawSmoothSpeed * Time.unscaledDeltaTime);
                    
                    // 水平偏航角平滑跟隨：
                    // 1. LerpAngle 自動走最短圓弧路徑（解決 359° 跨過 0° 時鏡頭倒轉 360° 的問題）
                    // 2. 1 - Exp(-speed * unscaledDeltaTime) 為標準幀率無關指數阻尼公式，
                    //    確保 30 / 60 / 144Hz 下的追焦速度完全一致，且在時空斷裂慢動作下鏡頭仍流暢不變慢
                    _yaw = Mathf.LerpAngle(_yaw, desiredEuler.y, damping);
                    // 垂直俯仰角平滑跟隨並鉗制在合法範圍內：
                    // 刻意加上 +8° 俯角偏移，讓鏡頭稍微由上往下越過角色肩膀俯視戰場，避免角色背影擋住鎖定目標
                    _pitch = Mathf.Clamp(
                        Mathf.Lerp(_pitch, desiredPitch + 8f, damping),
                        minPitch, maxPitch
                    );
                }
            }
            // 未鎖定狀態，且處於游標鎖定的 Gameplay
            else if(inputMgr != null && Cursor.lockState == CursorLockMode.Locked)
            {
                // 讀取本幀滑鼠 X / Y 移動增量
                Vector2 look = inputMgr.LookInput;
                // 滑鼠右移（look.x > 0）增加 Yaw，使鏡頭順時針右轉
                _yaw += look.x * mouseSensitivity;
                // 滑鼠上移（look.y > 0）減少 Pitch（負值為抬頭），並嚴格鉗制於 minPitch ~ maxPitch 之間
                _pitch = Mathf.Clamp(_pitch - look.y * mouseSensitivity, minPitch, maxPitch);
            }
            
            // 依計算完成的俯仰角與偏航角組合出最終攝影機旋轉（Roll 永遠鎖死為 0° 防止畫面傾斜）
            Quaternion camRot = Quaternion.Euler(_pitch, _yaw, 0f);
            // 計算從肩部錨點「往攝影機後方拉出」的單位方向向量（等同於 -camForward）
            Vector3 backDir = camRot * Vector3.back;

            // 先假設無障礙物，目標臂長為預設標準距離
            float targetDistance = defaultDistance;
            if(Physics.SphereCast(pivotPos, collisionRadius, backDir, out RaycastHit hit, defaultDistance, collisionLayers, QueryTriggerInteraction.Ignore))
            {
                // 若撞到牆壁或地面，將目標距離縮短至撞擊點再往前多預留 0.1m 的近裁剪面緩衝，並限制不小於 minDistance
                targetDistance = Mathf.Clamp(hit.distance - 0.1f, minDistance, defaultDistance);
            }

            // 非對稱防穿牆縮放策略：
            // 1. 遇牆拉近（targetDistance < _currentDistance）：立刻瞬縮到位，確保「零穿牆幀」。
            // 2. 離牆拉遠（targetDistance >= _currentDistance）：透過幀率無關指數阻尼平滑拉回，避免視角突然彈跳生硬。
            _currentDistance = targetDistance < _currentDistance ?
                                targetDistance :
                                Mathf.Lerp(_currentDistance, targetDistance, 1f - Mathf.Exp(-10 * Time.unscaledDeltaTime));
            
            Vector3 finalPos = pivotPos + backDir * _currentDistance;

            if(_shakeRemaining > 0f)
            {
                float dt = Time.unscaledDeltaTime;
                _shakeRemaining -= dt;
                if(_shakeRemaining > 0f)
                {
                    _shakeClock += dt * 80f;
                    float decay = _shakeRemaining / _shakeDuration;
                    Vector3 right = camRot * Vector3.right;
                    Vector3 up = camRot * Vector3.up;
                    finalPos += right * (Mathf.Sin(_shakeClock) * _shakeAmplitude * decay)
                                + up * (Mathf.Cos(_shakeClock * 1.25f) * _shakeAmplitude * 0.7f * decay);
                }
            }

            transform.SetPositionAndRotation(finalPos, camRot);
        }
    
        public void AddShake(float ampliude, float duration)
        {
            if(ampliude <= 0.1f || duration <= 0f) return;

            if(ampliude >= _shakeAmplitude || _shakeAmplitude <= 0f)
            {
                _shakeAmplitude = ampliude;
                _shakeDuration = duration;
                _shakeRemaining = duration;
            }
        }
    }
}