using System;
using Project.Core.SceneFlow;
using TMPro;
using UnityEngine;
using UnityEngine.UI;


namespace Project.View.UI
{
    /// <summary>
    /// HomeScene 大廳場景的進場與過場 UI 控制器
    /// </summary>
    public class SceneTransitionController : MonoBehaviour
    {
        [Header("UI元件")]
        [SerializeField] private Button startGameButton;
        [SerializeField] private GameObject loadingPanel;
        [SerializeField] private Slider progressSlider;
        [SerializeField] private TMP_Text progressText;   
        
        [Header("目標場景")]
        [SerializeField] private int tartgetSceneIndex = 2;

        // 換場防重入旗標
        private bool _isLoading;

        private void Start()
        {
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;

            if(loadingPanel != null)
            {
                loadingPanel.SetActive(false);
            }
            
            if(startGameButton != null)
            {
                startGameButton.onClick.AddListener(OnStartClicked);
            }
        }

        private void OnDestroy()
        {
            if(startGameButton != null)
            {
                startGameButton.onClick.RemoveListener(OnStartClicked);
            }
        }

        private async void OnStartClicked()
        {
            if(_isLoading) return;
            _isLoading = true;

            if(startGameButton != null)
            {
                startGameButton.interactable = false;
            }
            
            if(loadingPanel != null)
            {
                loadingPanel.SetActive(true);
            }
            UpdateProgress(0f);

            await SceneFlowService.LoadSceneAsync(tartgetSceneIndex, UpdateProgress);

            // 防止太早誤觸按鈕 按鈕先隱藏卻沒執行切場
            if(this == null) return;
            _isLoading = false;
            if(startGameButton != null) startGameButton.interactable = true;
            if(loadingPanel != null) loadingPanel.SetActive(false);
        }

        /// <summary>
        /// 接收 SceneFlowService 回報的歸一化載入進度
        /// </summary>
        private void UpdateProgress(float progress)
        {
            if(progressSlider != null)
            {
                progressSlider.value = progress;
            }

            if(progressText != null)
            {
                progressText.text = $"Loading... {Mathf.RoundToInt(progress * 100f)}%";
            }
        }
    }
}