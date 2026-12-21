using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Project.View.Input
{
    /// <summary>
    /// 基於 New Input System 的動態採樣輸入管理器。
    /// 職責：
    /// 1. 支援 Gameplay / UI 雙 Action Map 切換與游標鎖定狀態同步。
    /// 2. 內建 250ms 雙擊 W 跑步慣性偵測（鬆開所有方向鍵即結束慣性）。
    /// </summary>
    [DefaultExecutionOrder(-50)] // 鎖定最早執行，確保本幀雙擊 W 狀態機在 PlayerViewController(-20) 讀取前即更新完成
    public class InputMgr : MonoBehaviour
    {
        // 雙W 判定時間
        private const float DoubleTepWindowSec = 0.25f;

        [Header("Input Action Asset")]
        [SerializeField] private InputActionAsset inputActions;

        // Gameplay / UI 模式切換
        private InputActionMap _gameplayMap;
        private InputActionMap _uiMap;

        // 快取 Gameplay 底下的各別按鍵 Action
        private InputAction _moveAction;
        private InputAction _lookAction;
        private InputAction _dodgeAction;
        private InputAction _lockOnAction;
        private InputAction _basicAttackAction;
        private InputAction _skill1Action;
        private InputAction _skill2Action;
        private InputAction _exSpecialAciton;
        private InputAction _swichClassAction;

        // === 250ms 雙擊 W 偵測狀態 ===
        // 初始值設為 -10f（遠小於遊戲剛啟動的 0 秒），
        // 防止玩家在遊戲開始後 0.25 秒內第一次按 W 就被誤判為雙擊疾跑
        private float _lastFowardTapTime = -10f;    // 上次使用W的時間戳
        private bool _wasForwardPressed;            // 上一幀是否按著W
        private bool _isDoubleTapRun;               // 目前是否處於雙擊奔跑 

        // 外部快取
        public Vector2 MoveInput => _moveAction != null ? _moveAction.ReadValue<Vector2>() : Vector2.zero;  //WASD平面移動輸入量
        public Vector2 LookInput => _lookAction != null ? _lookAction.ReadValue<Vector2>() : Vector2.zero;  // 滑鼠視角移動增量
        public bool IsShiftHeld => _dodgeAction != null && _dodgeAction.IsPressed();                        // 持續按住Shift
        public bool DodgePressedThisFrame => _dodgeAction != null && _dodgeAction.WasPressedThisFrame();    // 本幀剛按下Shift邊緣觸發事件
        public bool LockOnPressedThisFrame => _lockOnAction != null && _lockOnAction.WasPressedThisFrame();   // 本幀剛按下滑鼠中邊緣觸發事件
        public bool IsDoubleTapWprintHeld => _isDoubleTapRun;

        public bool BasicAttackPressedThieFrame => _basicAttackAction != null &&_basicAttackAction.WasPressedThisFrame();
        public bool Skill1PressedThisFrame => _skill1Action != null && _skill1Action.WasPressedThisFrame();
        public bool Skill2PressedThisFrame => _skill2Action != null && _skill2Action.WasPressedThisFrame();
        public bool ExSpecialPressedThisFrame => _exSpecialAciton != null && _exSpecialAciton.WasPressedThisFrame();
        public bool SwitchClassPressedThisFrame => _swichClassAction != null && _swichClassAction.WasPressedThisFrame();


        private void Awake()
        {
            if(inputActions == null)
            {
                Debug.LogError("[InputMgr] 尚未指派 InputActionAsset！");
                return;
            }

            // 查找 Action Map
            _gameplayMap = inputActions.FindActionMap("Gameplay Action", throwIfNotFound: true);
            _uiMap = inputActions.FindActionMap("UI Action", throwIfNotFound: false);

            // 一次性快取所有核心戰鬥操作 Action   
            _moveAction = _gameplayMap.FindAction("Move", throwIfNotFound: true);
            _lookAction = _gameplayMap.FindAction("Look", throwIfNotFound: true);
            _dodgeAction = _gameplayMap.FindAction("Dodge", throwIfNotFound: true);
            _lockOnAction = _gameplayMap.FindAction("LockOn", throwIfNotFound: true);

            _basicAttackAction = _gameplayMap.FindAction("BasicAttack", throwIfNotFound: false);
            _skill1Action = _gameplayMap.FindAction("Skill1", throwIfNotFound: false);
            _skill2Action = _gameplayMap.FindAction("Skill2", throwIfNotFound: false);
            _exSpecialAciton = _gameplayMap.FindAction("ExSpecial", throwIfNotFound: false);
            _swichClassAction = _gameplayMap.FindAction("SwitchClass", throwIfNotFound: false);
        }

        private void OnEnable()
        {
            // 元件啟用時預設切入 Gameplay 操控模式並鎖定游標
            SwitchToGameplay();
        }

        private void OnDisable()
        {
            // 元件停用或銷毀時關閉所有 Action Map，防止殘留監聽
            _gameplayMap?.Disable();
            _uiMap?.Disable();
        }

        private void Update()
        {
            // 每渲染幀更新雙擊 W 狀態機
            UpdateDoubleTapForward();
        }

        /// <summary>
        /// 切換至戰鬥／探索操作模式。
        /// 停用 UI 輸入、啟用 Gameplay 輸入，並將滑鼠游標鎖定於視窗中央且隱藏。
        /// </summary>
        public void SwitchToGameplay()
        {
            _gameplayMap?.Enable();
            _uiMap?.Disable();

            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }

        /// <summary>
        /// 切換至 UI 介面模式（例如開啟 ESC 設定選單、大廳面板或整備台時呼叫）。
        /// 凍結角色移動與戰鬥輸入、清除雙擊跑步殘留狀態，並釋放顯示滑鼠游標。
        /// </summary>
        public void SwitchToUI()
        {
            _gameplayMap?.Disable();
            _uiMap.Enable();

            // 防止開選單前正好處於雙擊疾跑，關閉選單回到遊戲時角色莫名維持跑步狀態
            _isDoubleTapRun = false;

            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }

        /// <summary>
        /// 偵測 250ms 內連續兩次按下前向鍵（W），進入跑步慣性；
        /// 慣性啟動後只要仍持續按住任意方向鍵（例如轉向 W+A / W+D 甚至 S）就會維持疾跑，
        /// 直到完全鬆開所有方向鍵才解除。
        /// </summary>
        private void UpdateDoubleTapForward()
        {
            Vector2 move = MoveInput;
            // 鍵盤數位輸入與手把搖桿微幅漂移防誤觸
            bool isForwardNow = move.y > 0.5f;

            // 【上升沿偵測（Rising Edge）】只在「上一幀未按、本幀剛按下」的瞬間觸發一次，
            // 避免長按 W 期間每幀都把 _lastForwardTapTime 覆蓋掉
            if(isForwardNow && !_wasForwardPressed)
            {
                // 使用 Time.unscaledTime 而非 Time.time：
                // 確保即使後續實作慢動作或時間縮放，玩家的 250ms 雙擊判定手感也不會變形
                float now = Time.unscaledTime;
                // 觸發雙W奔跑
                if(now - _lastFowardTapTime <= DoubleTepWindowSec)
                {
                    _isDoubleTapRun = true;
                }
                // 更新W最後使用時間
                _lastFowardTapTime = now;
            }
            
            // 所有按鍵鬆開
            // 結束跑步
            if(move.sqrMagnitude < 0.01f)
            {
                _isDoubleTapRun = false;
            }

            // 保存本幀是否使用W
            _wasForwardPressed = isForwardNow;
        }
    }
}