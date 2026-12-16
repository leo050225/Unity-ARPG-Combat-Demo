using Project.Core.SceneFlow;
using TMPro;
using UnityEngine;
using UnityEngine.UI;


namespace Project.View.UI
{
    /// <summary>
    /// HomeScene 極簡大廳控制器：點擊開始後顯示進度條，呼叫標準四步清場協定進入 GameWorldScene。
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

        private bool _isLoding;

        private void Start()
        {
            // 大廳介面解鎖並顯示滑鼠游標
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
                startGameButton.onClick.RemoveAllListeners();
            }
        }

        private async void OnStartClicked()
        {
            if(_isLoding) return;
            _isLoding = true;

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
        }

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