using Project.Core.Events;
using Project.Simulation.Combat;
using Project.View.Input;
using UnityEngine;

namespace Project.View.Camera
{
    /// <summary>
    /// 動作遊戲防穿牆第三人稱攝影機控制器
    /// </summary>
    [DefaultExecutionOrder(10)]
    public sealed class ThirdPersonCameraController : MonoBehaviour
    {
        [Header("跟隨與輸入")]
        [SerializeField] private Transform followTarget;
        [SerializeField] private InputMgr inputMgr;

        [Header("角度與靈敏度")]
        [SerializeField] private float mouseSensitivity = 0.15f;    // 滑鼠轉動視角靈敏度倍率
        [SerializeField] private float minPitch = -30f;             // 視角轉動仰角 下限
        [SerializeField] private float maxPitch = 65f;              // 視角轉動仰角 上限
        [SerializeField] private float lockOnYawSmoothSpeed = 10f;  // 鎖定時鏡頭 Yaw 和 Pitch 的平滑速度

        [Header("肩部錨點與防穿牆")]
        [SerializeField] private Vector3 pivotOffset = new Vector3(0f, 1.5f, 0f);   // 攝影機中心 相對 角色腳底 世界高度偏移
        [SerializeField] private float defaultDistance = 4.2f;                      // 無遮擋時 攝影機距離錨點的標準長度
        [SerializeField] private float minDistance = 0.8f;                          // 貼牆壓縮距離下限 防止穿模
        [SerializeField] private float collisionRadius = 0.25f;                     // 防穿牆球體半徑
        [SerializeField] private LayerMask collisionLayers;                         // 防穿牆遮罩

        private float _yaw;                 // 攝影機 水平偏航角
        private float _pitch = 15f;         // 攝影機 垂直俯仰角
        private float _currentDistance;     // 目前 攝影機和錨點間距
        private Vector3 _swapPivotOffset;   // 切人過渡用的暫時錨點補償偏移

        // 中鍵鎖敵追蹤狀態
        private bool _isLockedOn;
        private ILockableTarget _lockTarget;
        private Vector3 _lockTargetFallbackPos; // 鎖定的保底位置
        
        // 震屏計時狀態
        private float _shakeRemaining;  // 震屏剩餘秒數
        private float _shakeDuration;   // 本次震屏總時長
        private float _shakeAmplitude;  // 本次震屏最大振幅
        private float _shakeClock;      // 驅動正餘弦高頻震盪的累加相位角
        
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
                return r.sqrMagnitude > 0.0001f ? r.normalized : Vector3.right;
            }
        }

        private void Awake()
        {
            _currentDistance = defaultDistance;
            // 繼承攝影機場景中預設歐拉角方向 避免play後甩回0度
            _yaw = transform.eulerAngles.y;
        }

        private void OnEnable() {
            EventBus.Subscribe<LockOnTargetChangedEvent>(OnLockOnChanged);
        }

        private void OnDisable() {
            EventBus.Unsubscribe<LockOnTargetChangedEvent>(OnLockOnChanged);
        }

        /// <summary>
        /// 由外層（SquadViewController 或 PlayerViewController）注入鎖定目標的純介面參考
        /// 讓攝影機能每幀即時讀取動態移動中的 LockPointPosition，而非停留在鎖定當下的舊快照座標
        /// </summary>
        public void SetLockTarget(ILockableTarget target)
        {
            _lockTarget = target;
        }

        /// <summary>
        /// 切換攝影機追蹤目標
        /// </summary>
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

        /// <summary>
        /// 響應 TargetLockSystem 廣播的鎖定變更事件
        /// </summary>
        private void OnLockOnChanged(LockOnTargetChangedEvent evt)
        {
            // 0代表無鎖定
            _isLockedOn = evt.TargetId != 0;
            // 記錄事件內的目標位置 作為保底追蹤位置
            _lockTargetFallbackPos = evt.TargetPos;
            // 若已解除鎖定
            if(!_isLockedOn)
            {
                // 清空敵人位置強引用 避免敵人回收或追蹤舊目標
                _lockTarget = null;
            }
        }
        
        /// <summary>
        /// 負責最終鏡頭定位
        /// 切人偏移衰減 → 鎖敵／自由旋轉更新 → SphereCast 非對稱防穿牆 → 震屏偏移疊加 → 單次寫入 Transform
        /// </summary>
        private void LateUpdate()
        {
            if(followTarget == null) return;

            // 1. 切人樞紐補償偏移平滑歸零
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

            // 組合當幀實際旋轉樞紐（角色平滑插值座標 + 切人過渡補償 + 肩部高度偏移）
            Vector3 pivotPos = followTarget.position + _swapPivotOffset + pivotOffset;

            // 2. 更新攝影機偏航角（Yaw）與俯仰角（Pitch）
            // 鎖定目標時
            if(_isLockedOn)
            {
                // 讀取位置
                Vector3 targetPos = (_lockTarget != null && _lockTarget.IsAlive)
                    ? _lockTarget.LockPointPosition
                    : _lockTargetFallbackPos;

                Vector3 dir = targetPos - pivotPos;
                
                if(dir.sqrMagnitude > 0.01f)
                {
                    Quaternion desiredRot = Quaternion.LookRotation(dir.normalized, Vector3.up);
                    Vector3 desiredEuler = desiredRot.eulerAngles;

                    // 將 Unity [0, 360) 歐拉 X 角正規化至 (-180, 180]，以便正確對齊負值仰角並進行 Clamp
                    float desiredPitch = desiredEuler.x > 180f ? desiredEuler.x - 360 : desiredEuler.x;
                    
                    // 標準幀率無關指數阻尼係數
                    float damping = 1f - Mathf.Exp(-lockOnYawSmoothSpeed * Time.unscaledDeltaTime);
                    
                    // Yaw 使用 LerpAngle 自動走最短圓弧路徑（防止 359° 跨過 0° 時倒轉一圈）
                    _yaw = Mathf.LerpAngle(_yaw, desiredEuler.y, damping);

                    // Pitch 刻意加上 +8° 俯視偏置，讓鏡頭略微從角色斜上方俯瞰，避免角色背影遮擋目標動作
                    _pitch = Mathf.Clamp(
                        Mathf.Lerp(_pitch, desiredPitch + 8f, damping),
                        minPitch, maxPitch
                    );
                }
            }
            // 未鎖定且游標處於 Gameplay 鎖定狀態 由滑鼠增量自由旋轉鏡頭
            else if(inputMgr != null && Cursor.lockState == CursorLockMode.Locked)
            {
                Vector2 look = inputMgr.LookInput;

                _yaw += look.x * mouseSensitivity;

                _pitch = Mathf.Clamp(_pitch - look.y * mouseSensitivity, minPitch, maxPitch);
            }
            
            // 3. 合成最終旋轉
            Quaternion camRot = Quaternion.Euler(_pitch, _yaw, 0f);
            // 鎖定位置向攝影機的方向 給後面偵測是否中間有物體
            Vector3 backDir = camRot * Vector3.back;

            // 4. 防穿牆球體掃描
            float targetDistance = defaultDistance;
            if(Physics.SphereCast(pivotPos, collisionRadius, backDir, out RaycastHit hit, defaultDistance, collisionLayers, QueryTriggerInteraction.Ignore))
            {
                // 撞牆時扣掉 0.1m 近裁剪緩衝並鉗制至不低於 minDistance
                targetDistance = Mathf.Clamp(hit.distance - 0.1f, minDistance, defaultDistance);
            }

            _currentDistance = targetDistance < _currentDistance ?
                                targetDistance :
                                Mathf.Lerp(_currentDistance, targetDistance, 1f - Mathf.Exp(-10 * Time.unscaledDeltaTime));
            
            // 最終攝影機位置
            Vector3 finalPos = pivotPos + backDir * _currentDistance;

            // 5. 疊加程序化雙軸震屏偏移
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
                    // 使用sin和cos波形特性來做振幅變換
                    finalPos += right * (Mathf.Sin(_shakeClock) * _shakeAmplitude * decay)
                                + up * (Mathf.Cos(_shakeClock * 1.25f) * _shakeAmplitude * 0.7f * decay);
                }
            }

            transform.SetPositionAndRotation(finalPos, camRot);
        }
        
        /// <summary>
        /// 觸發程序化攝影機震屏
        /// 大震動會蓋過小震動
        /// </summary>
        public void AddShake(float amplitude, float duration)
        {
            if(amplitude <= 0.001f || duration <= 0f) return;

            if(amplitude >= _shakeAmplitude || _shakeRemaining <= 0f)
            {
                _shakeAmplitude = amplitude;
                _shakeDuration = duration;
                _shakeRemaining = duration;
            }
        }
    }
}