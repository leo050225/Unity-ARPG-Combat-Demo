using System;
using System.Text;
using Project.Core.Debugging;
using Project.Core.Events;
using Project.Core.FrameRate;
using Project.Simulation;
using Project.Simulation.Combat;
using Project.View.Player;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Project.View.UI
{
    /// <summary>
    /// 作品集展示專用極簡 HUD：
    /// 1. 鎖定準心世界座標投影（零 LayoutGroup，單一 RectTransform 位移）。
    /// 2. 左上角 0 GC 狀態列：FPS / 幀耗時 / F3 切換 30-60-無限制 / 60Hz SimTicks / 當前職業 / F2 狀態。
    /// 3. 按 F4 可一鍵隱藏 HUD（方便錄製純淨戰鬥畫面）。
    /// </summary>
    [DefaultExecutionOrder(20)] // 晚於 ThirdPersonCameraController(10)，確保準心投影與當幀鏡頭完全對齊
    public sealed class DemoOverlayHUD : MonoBehaviour
    {
        [SerializeField] private bool startVisible = false;

        [Header("場景參考")]
        [SerializeField] private SquadViewController squadController;
        [SerializeField] private UnityEngine.Camera mainCamera;

        [Header("UI 元件（Screen Space - Overlay Canvas 底下）")]
        [SerializeField] private GameObject hudRoot;
        [SerializeField] private TMP_Text statusText;
        [SerializeField] private RectTransform lockReticleRect;

        [Header("更新頻率與準心旋轉")]
        [SerializeField] private float textRefreshInterval = 0.2f;
        [SerializeField] private float reticleSpinSpeed = 90f;

        private readonly StringBuilder _sb = new StringBuilder(256);
        private Action<SquadSwappedEvent> _onSquadSqapped;

        private int _activeSlowIndex;
        private int _frameCounter;
        private float _accumulatedUnscaledTime;
        private bool _isHudVisible = false;
        private bool _forceRefreshNextFrame;

        private void Awake()
        {
            if(mainCamera == null) mainCamera = UnityEngine.Camera.main;

            _onSquadSqapped = OnSquadSwapped;

            _isHudVisible = startVisible;
            if (hudRoot != null)
            {
                hudRoot.SetActive(_isHudVisible);
            }

            if(lockReticleRect != null)
            {
                lockReticleRect.gameObject.SetActive(false);
            }
        }

        private void OnEnable()
        {
            EventBus.Subscribe(_onSquadSqapped);
        }

        private void OnDisable()
        {
            EventBus.Unsubscribe(_onSquadSqapped);
        }

        private void Update()
        {
            Keyboard kb = Keyboard.current;
            if(kb != null)
            {
                // F3：實機循環切換 30 FPS -> 60 FPS -> 無限制高刷（驗證 60Hz 固定步長＋插值）
                if(kb.f3Key.wasPressedThisFrame && FrameRateController.Active != null)
                {
                    CycleFrameRateMode();
                }

                // F4：開關角落 HUD
                if (kb.f4Key.wasPressedThisFrame && hudRoot != null)
                {
                    _isHudVisible = !_isHudVisible;
                    hudRoot.SetActive(_isHudVisible);

                    if (_isHudVisible && statusText != null)
                    {
                        float dt = Time.unscaledDeltaTime;
                        int fps = dt > 0.0001f ? Mathf.RoundToInt(1f / dt) : 0;
                        RebuildStatusTextZeroGC(fps, dt * 1000f);
                        _frameCounter = 0;
                        _accumulatedUnscaledTime = 0f;
                    }
                }
            }

            // [修正] 隱藏或無文字元件時直接返回，不在背景執行
            if (!_isHudVisible || statusText == null) return;

            // [修正] 補回幀數與時間累加
            _frameCounter++;
            _accumulatedUnscaledTime += Time.unscaledDeltaTime;

            if(_accumulatedUnscaledTime >= textRefreshInterval || _forceRefreshNextFrame)
            {
                float avgDelta = _frameCounter > 0
                    ? _accumulatedUnscaledTime / _frameCounter
                    : Time.unscaledDeltaTime;
                int fps = avgDelta > 0.0001f ? Mathf.RoundToInt(1f / avgDelta) : 0;
                float frameMs = avgDelta * 1000f;

                RebuildStatusTextZeroGC(fps, frameMs);

                _frameCounter = 0;
                _accumulatedUnscaledTime = 0f;
                _forceRefreshNextFrame = false;
            }
        }

        private void LateUpdate()
        {
            UpdateLockRaticle();
        }

        private void UpdateLockRaticle()
        {
            if(lockReticleRect == null || squadController == null || mainCamera == null) return;

            ILockableTarget target = squadController.CurrentLockTarget;

            if(target == null || !target.IsAlive)
            {
                if(lockReticleRect.gameObject.activeSelf)
                {
                    lockReticleRect.gameObject.SetActive(false);
                }
                return;
            }

            Vector3 screenPos = mainCamera.WorldToScreenPoint(target.LockPointPosition);
            bool isInFront = screenPos.z > 0.01f;

            if(lockReticleRect.gameObject.activeSelf != isInFront)
            {
                lockReticleRect.gameObject.SetActive(isInFront);
            }

            if(isInFront)
            {
                lockReticleRect.position = new Vector3(screenPos.x, screenPos.y, 0f);
                lockReticleRect.Rotate(0f, 0f, -reticleSpinSpeed * Time.unscaledDeltaTime);
            }
        }

        private void CycleFrameRateMode()
        {
            FrameRateMode next = FrameRateController.Active.CurrentMode switch
            {
                FrameRateMode.Fps30 => FrameRateMode.Fps60,
                FrameRateMode.Fps60 => FrameRateMode.Unlimited,
                _ => FrameRateMode.Fps30
            };
            FrameRateController.Active.SetFrameRateMode(next, saveToPrefs: false);
            _forceRefreshNextFrame = true;
        }

        private void OnSquadSwapped(SquadSwappedEvent evt)
        {
            _activeSlowIndex = evt.IncomingSlotIndex;
            _forceRefreshNextFrame = true;
        }

        private void RebuildStatusTextZeroGC(int fps, float frameMs)
        {
            _sb.Clear();

            // 第 1 行：FPS 與單幀耗時
            _sb.Append("FPS: ").Append(fps).Append("(");
            AppendOneDecimal(_sb, frameMs);
            _sb.Append("ms)\n");

            // 第 2 行：幀率檔位與 60Hz 單幀邏輯步數（30幀=2 / 60幀=1 / 高刷=0~1）
            _sb.Append("Cap[F3]:");
            if(FrameRateController.Active != null)
            {
                switch(FrameRateController.Active.CurrentMode)
                {
                    case FrameRateMode.Fps30:
                        _sb.Append("30 FPS");
                        break;
                    case FrameRateMode.Fps60:
                        _sb.Append("60 FPS");
                        break;
                    default:
                        _sb.Append("Unlimited");
                        break;
                }
            }
            else
            {
                _sb.Append("N/A");
            }

            int ticks = GameSimulation.Active != null ? GameSimulation.Active.LastFrameTickCount : 0;
            _sb.Append(" | 60Hz Ticks/Frame: ").Append(ticks).Append('\n');

            // 第 3 行：當前主控職業與 F2 線框狀態
            _sb.Append("Unit [Tab]: ");
            _sb.Append(_activeSlowIndex == 0 ? "Fist Brawler" : "Kick Striker");
            _sb.Append(" | DebugDraw [F2]: ");
            _sb.Append(RuntimeDebugDraw.IsEnabled ? "ON" : "OFF");

            // TMP_Text.SetText(StringBuilder) 全程 0 GC，不配置新 string
            statusText.SetText(_sb);
        }

        private static void AppendOneDecimal(StringBuilder sb, float value)
        {
            int tenths = Mathf.RoundToInt(value * 10f);
            int whole = tenths / 10;
            int frac = tenths % 10;
            if(frac < 0) frac = -frac;
            sb.Append(whole).Append('.').Append(frac);
        }
    }
}