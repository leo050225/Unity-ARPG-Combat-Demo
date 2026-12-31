using System;
using Project.Core.Events;
using Project.Simulation.Combat;
using UnityEngine;

namespace Project.View.Combat
{
    /// <summary>
    /// 測試木樁受擊視覺回饋（震動回彈 + 材質閃白）。
    /// 純事件驅動、無 Coroutine、熱路徑 0 GC，且採獨立材質實例維持 SRP Batcher 相容。
    /// </summary>
    public sealed class DummyHitFeedbackView : MonoBehaviour
    {
        private static readonly int HashBaseColor = Shader.PropertyToID("_BaseColor");  // URP 標準 Shader
        private static readonly int HashLegacyColor = Shader.PropertyToID("_Color");    // Built-in 舊版 Shader

        [Header("目標綁定（留空自動抓取自身物件）")]
        [SerializeField] private Transform visualShakeRoot;
        [SerializeField] private Renderer targetRenderer;
        [Tooltip("若同物件掛有 DummyLockTarget (ILockableTarget)，Awake 會自動讀取 EntityId")]
        [SerializeField] private int fallbackEntityId = 1001;

        [Header("受擊回饋參數")]
        [SerializeField] private Color flashColor = new Color(1.6f, 1.4f, 1.2f, 1f);
        [SerializeField] private float lightFlashDuration = 0.08f;  // 輕擊閃白持續真實秒數
        [SerializeField] private float heavyFlashDuration = 0.14f;  // 重擊閃白持續真實秒數
        [SerializeField] private float lightShakeAmplitude = 0.08f; // 輕擊受擊水平振幅（公尺）
        [SerializeField] private float heavyShakeAmplitude = 0.18f; // 重擊受擊水平振幅（公尺）
        [SerializeField] private float shakeDuration = 0.16f;       // 單次受擊震動總時長（秒）

        private int _entityId;                          // 實體 ID
        private Vector3 _baseLocalPos;                  // 靜止時的初始局部座標
        private Material _runtimeMaterial;              // 專屬於本實例的執行期材質副本
        private int _colorPropId;                       // 本材質實際使用的顏色屬性
        private Color _originalColor = Color.white;     // 閃白結束後應還原的原始基底色

        private float _flashRemaining;  // 閃白剩餘秒數
        private float _shakeRemaining;  // 震動剩餘秒數
        private float _shakeAmplitude;  // 本次震動峰值振幅
        private float _shakePhase;      // 驅動雙軸正餘弦高頻震盪的累加相位

        private Action<CombatHitConfirmedEvent> _onHitHandler;

        private void Awake()
        {
            if(visualShakeRoot == null)
            {
                visualShakeRoot = transform;
            }
            _baseLocalPos = visualShakeRoot.localPosition;

            ILockableTarget lockable = GetComponent<ILockableTarget>();
            _entityId = lockable != null ? lockable.EntityId : fallbackEntityId;

            if(targetRenderer == null)
            {
                targetRenderer = GetComponentInChildren<Renderer>();
            }

            if(targetRenderer != null)
            {
                // 建立單份實例材質（於 OnDestroy 顯式銷毀防洩漏），避免使用 MaterialPropertyBlock 打斷 SRP Batcher
                _runtimeMaterial = targetRenderer.material;
                if(_runtimeMaterial.HasProperty(HashBaseColor))
                {
                    _colorPropId = HashBaseColor;
                    _originalColor = _runtimeMaterial.GetColor(HashBaseColor);
                }
                else if(_runtimeMaterial.HasProperty(HashLegacyColor))
                {
                    _colorPropId = HashLegacyColor;
                    _originalColor = _runtimeMaterial.GetColor(HashLegacyColor);
                }
            }
            _onHitHandler = OnCombatHit;
        }

        private void OnEnable()
        {
            EventBus.Subscribe(_onHitHandler);   
        }

        private void OnDisable()
        {
            EventBus.Unsubscribe(_onHitHandler);
            ResetVisualImmediate();
        }

        private void OnDestroy()
        {
            if(_runtimeMaterial != null)
            {
                Destroy(_runtimeMaterial);
                _runtimeMaterial = null;
            }
        }

        /// <summary>
        /// 命中確認事件回呼：僅響應 TargetEntityId 與自身相符的事件
        /// 依輕重擊設定閃白時長與震動幅度，並於當幀立即寫入高亮閃白色
        /// </summary>
        private void OnCombatHit(CombatHitConfirmedEvent evt)
        {
            if(evt.TargetEntityId != _entityId) return;

            _flashRemaining = evt.IsHeavyAttack ? heavyFlashDuration : lightFlashDuration;
            _shakeRemaining = shakeDuration;
            _shakeAmplitude = evt.IsHeavyAttack ? heavyShakeAmplitude : lightShakeAmplitude;
            _shakePhase = 0;

            if(_runtimeMaterial != null && _colorPropId != 0)
            {
                _runtimeMaterial.SetColor(_colorPropId, flashColor);
            }
        }

        private void Update()
        {
            float dt = Time.unscaledDeltaTime;

            // 1. 閃白結束 還原顏色
            if(_flashRemaining > 0f)
            {
                _flashRemaining -= dt;
                if(_flashRemaining <= 0f && _runtimeMaterial != null && _colorPropId != 0)
                {
                    _runtimeMaterial.SetColor(_colorPropId, _originalColor);
                }
            }

            // 2. 受擊高頻阻尼震動
            if(_shakeRemaining > 0f)
            {
                _shakeRemaining -= dt;
                if(_shakeRemaining <= 0f)
                {
                    visualShakeRoot.localPosition = _baseLocalPos;
                }
                else
                {
                    _shakePhase += dt * 75f;
                    float decay = _shakeRemaining / shakeDuration;
                    float offsetX = Mathf.Sin(_shakePhase) * _shakeAmplitude * decay;
                    float offsetZ = Mathf.Cos(_shakePhase * 1.3f) * _shakeAmplitude * decay;
                    visualShakeRoot.localPosition = _baseLocalPos + new Vector3(offsetX, 0f, offsetZ);
                }
            }
        }

        /// <summary>
        /// 強制清零計時器並立即還原初始位置與原始材質色
        /// </summary>
        private void ResetVisualImmediate()
        {
            _flashRemaining = 0f;
            _shakeRemaining = 0f;
            if(visualShakeRoot != null) visualShakeRoot.localPosition = _baseLocalPos;
            if(_runtimeMaterial != null && _colorPropId != 0)
            {
                _runtimeMaterial.SetColor(_colorPropId, _originalColor);
            }
        }
    }
}