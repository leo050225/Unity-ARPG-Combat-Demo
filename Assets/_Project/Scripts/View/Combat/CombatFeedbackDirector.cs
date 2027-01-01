using System;
using Project.Core.Events;
using Project.View.Camera;
using UnityEngine;

namespace Project.View.Combat
{
    /// <summary>
    /// 全域戰鬥音畫回饋控制
    /// </summary>
    [RequireComponent(typeof(AudioSource))]
    public sealed class CombatFeedbackDirector : MonoBehaviour
    {
        [Header("攝影機震屏連結")]
        [SerializeField] private ThirdPersonCameraController cameraController;

        [Header("4 顆基礎免費音效（留空時自動靜默跳過，不報錯）")]
        [SerializeField] private AudioClip swingClip;
        [SerializeField] private AudioClip lightHitClip;
        [SerializeField] private AudioClip heavyHitClip;
        [SerializeField] private AudioClip quickSwapClip;

        [Header("音量與震屏強度")]
        [Range(0f,1f)] [SerializeField] private float sfxVolume = 0.75f;
        [SerializeField] private float lightShakeAmp = 0.05f;
        [SerializeField] private float lightShakeDur = 0.07f;
        [SerializeField] private float heavyShakeAmp = 0.14f;
        [SerializeField] private float heavyShakeDur = 0.14f;

        private AudioSource _audioSource;
        private Action<SkillStartedEvent> _onSkillStarted;
        private Action<CombatHitConfirmedEvent> _onHitConfirmed;
        private Action<SquadSwappedEvent> _onSquadSwapped;

        private void Awake()
        {
            _audioSource = GetComponent<AudioSource>();
            _audioSource.playOnAwake = false;
            _audioSource.spatialBlend = 0f;

            _onSkillStarted = OnSkillStarted;
            _onHitConfirmed = OnHitConfirmed;
            _onSquadSwapped = OnSquadSwapped;
        }

        private void OnEnable()
        {
            EventBus.Subscribe(_onSkillStarted);
            EventBus.Subscribe(_onHitConfirmed);
            EventBus.Subscribe(_onSquadSwapped);
        }

        private void OnDisable()
        {
            EventBus.Unsubscribe(_onSkillStarted);
            EventBus.Unsubscribe(_onHitConfirmed);
            EventBus.Unsubscribe(_onSquadSwapped);
        }

        /// <summary>
        /// 招式起手 播放揮空風聲
        /// </summary>
        private void OnSkillStarted(SkillStartedEvent evt)
        {
            PlayOneShotRandomPitch(swingClip, sfxVolume * 0.7f);
        }

        /// <summary>
        /// 命中確認回呼
        /// </summary>
        /// <param name="evt"></param>
        private void OnHitConfirmed(CombatHitConfirmedEvent evt)
        {
            if(evt.IsHeavyAttack)
            {
                PlayOneShotRandomPitch(heavyHitClip != null ? heavyHitClip : lightHitClip, sfxVolume);
                cameraController?.AddShake(heavyShakeAmp, heavyShakeDur);
            }
            else
            {
                PlayOneShotRandomPitch(lightHitClip, sfxVolume * 0.85f);
                cameraController?.AddShake(lightShakeAmp, lightShakeDur);
            }
        }

        /// <summary>
        /// 實戰無縫切人
        /// </summary>
        private void OnSquadSwapped(SquadSwappedEvent evt)
        {
            PlayOneShotRandomPitch(quickSwapClip, sfxVolume * 0.85f);   
        }

        /// <summary>
        /// 播放單發音效
        /// 透過 ±5% 微幅隨機音高 消除連續播放重複感
        /// </summary>
        private void PlayOneShotRandomPitch(AudioClip clip, float volume)
        {
            if(clip == null || _audioSource == null) return;

            _audioSource.pitch = UnityEngine.Random.Range(0.95f, 1.05f);
            _audioSource.PlayOneShot(clip, volume);
        }
    }
}