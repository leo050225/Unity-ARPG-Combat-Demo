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
        private static readonly int HashBaseColor = Shader.PropertyToID("_BaseColor");
        private static readonly int HashLegacyColor = Shader.PropertyToID("_Color");

        [Header("目標綁定（留空自動抓取自身物件）")]
        [SerializeField] private Transform visualShakeRoot;
        [SerializeField] private Renderer targetRenderer;
        [Tooltip("若同物件掛有 DummyLockTarget (ILockableTarget)，Awake 會自動讀取 EntityId")]
        [SerializeField] private int fallbackEntityId = 1001;

        [Header("受擊回饋參數")]
        [SerializeField] private Color flashColor = new Color(1.6f, 1.4f, 1.2f, 1f);
        [SerializeField] private float lightFlashDuration = 0.08f;
        [SerializeField] private float heavyFlashDuration = 0.14f;
        [SerializeField] private float lightShakeAmplitude = 0.08f;
        [SerializeField] private float heavyShakeAmplitude = 0.18f;
        [SerializeField] private float shakeDuration = 0.16f;

        private int _entityId;
        private Vector3 _baseLocalPos;
        private Material _runtimeMaterial;
        private int _colorPropId;
        private Color _originalColor = Color.white;

        private float _flashRemaining;
        private float _shakeRemaining;
        private float _shakeAmplitude;
        private float _shakePhase;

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
                if(targetRenderer != null)
                {
                    // 建立單份實例材質（於 OnDestroy 顯式銷毀防洩漏），避免使用 MaterialPropertyBlock 打斷 SRP Batcher
                    _runtimeMaterial = targetRenderer.material;
                    if(_runtimeMaterial.HasProperty(HashBaseColor))
                    {
                        _colorPropId = HashBaseColor;
                        _originalColor = _runtimeMaterial.GetColor(HashLegacyColor);
                    }
                    else if(_runtimeMaterial.HasProperty(HashBaseColor))
                    {
                        _colorPropId = HashLegacyColor;
                        _originalColor = _runtimeMaterial.GetColor(HashLegacyColor);
                    }
                }

                _onHitHandler = OnCombatHit;
            }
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

            // 1. 閃白還原
            if(_flashRemaining > 0f)
            {
                _flashRemaining -= dt;
                if(_flashRemaining <= 0f && _runtimeMaterial != null && _colorPropId != 0)
                {
                    _runtimeMaterial.SetColor(_colorPropId, _originalColor);
                }
            }

            // 2. 受擊高頻阻尼震動（純三角函數，0 GC）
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