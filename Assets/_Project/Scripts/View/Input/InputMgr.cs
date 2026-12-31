using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Project.View.Input
{
    /// <summary>
    /// View層 輸入總管
    /// </summary>
    [DefaultExecutionOrder(-50)] // 鎖定最早執行，確保本幀雙擊 W 狀態機在 PlayerViewController(-20) 讀取前即更新完成
    public class InputMgr : MonoBehaviour
    {
        
        [Header("Input Action Asset")]
        [SerializeField] private InputActionAsset inputActions;

        private const float DoubleTepWindowSec = 0.25f;

        private InputActionMap _gameplayMap;
        private InputActionMap _uiMap;

        private InputAction _moveAction;
        private InputAction _lookAction;
        private InputAction _dodgeAction;
        private InputAction _lockOnAction;
        private InputAction _basicAttackAction;
        private InputAction _skill1Action;
        private InputAction _skill2Action;
        private InputAction _exSpecialAciton;
        private InputAction _swichClassAction;

        // 雙W
        private float _lastFowardTapTime = -10f;    // 上次使用W的時間戳
        private bool _wasForwardPressed;            // 上一幀是否按著W
        private bool _isDoubleTapRun;               // 目前是否處於雙擊奔跑 

        // 快取
        public Vector2 MoveInput => _moveAction != null ? _moveAction.ReadValue<Vector2>() : Vector2.zero;
        public Vector2 LookInput => _lookAction != null ? _lookAction.ReadValue<Vector2>() : Vector2.zero;
        public bool IsShiftHeld => _dodgeAction != null && _dodgeAction.IsPressed();
        public bool DodgePressedThisFrame => _dodgeAction != null && _dodgeAction.WasPressedThisFrame();
        public bool LockOnPressedThisFrame => _lockOnAction != null && _lockOnAction.WasPressedThisFrame();
        public bool IsDoubleTapWprintHeld => _isDoubleTapRun;

        // 戰鬥技能與切人邊緣觸發屬性
        public bool BasicAttackPressedThieFrame => _basicAttackAction != null &&_basicAttackAction.WasPressedThisFrame();
        public bool Skill1PressedThisFrame => _skill1Action != null && _skill1Action.WasPressedThisFrame();
        public bool Skill2PressedThisFrame => _skill2Action != null && _skill2Action.WasPressedThisFrame();
        public bool ExSpecialPressedThisFrame => _exSpecialAciton != null && _exSpecialAciton.WasPressedThisFrame();
        public bool SwitchClassPressedThisFrame => _swichClassAction != null && _swichClassAction.WasPressedThisFrame();


        private void Awake()
        {
            _gameplayMap = inputActions.FindActionMap("Gameplay Action", throwIfNotFound: true);
            _uiMap = inputActions.FindActionMap("UI Action", throwIfNotFound: false);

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

        /// <summary>
        /// 元件啟用時預設進入遊玩操控模式
        /// </summary>
        private void OnEnable()
        {
            SwitchToGameplay();
        }

        /// <summary>
        /// 元件停用或物件銷毀時一併關閉兩組 Action Map
        /// </summary>
        private void OnDisable()
        {
            _gameplayMap?.Disable();
            _uiMap?.Disable();
        }

        /// <summary>
        /// 隨每個渲染幀更新雙擊前向鍵慣性狀態機
        /// </summary>
        private void Update()
        {
            UpdateDoubleTapForward();
        }

        /// <summary>
        /// 切換至遊玩操控模式
        /// </summary>
        public void SwitchToGameplay()
        {
            _gameplayMap?.Enable();
            _uiMap?.Disable();

            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }

        /// <summary>
        /// 切換至介面操作模式
        /// </summary>
        public void SwitchToUI()
        {
            _gameplayMap?.Disable();
            _uiMap?.Enable();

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