using UnityEngine;

namespace Project.View.Rendering
{
    /// <summary>
    /// 表現層高刷防抖渲染插值元件
    /// 維持不同幀下 畫面的流暢性
    /// </summary>
    public sealed class InterpolatedTransformView : MonoBehaviour
    {
        /// <summary>
        /// 依當前幀的插值係數更新視覺節點的世界座標與旋轉
        /// </summary>
        public void ApplyInterpolation(
            Vector3 prevPos,
            Vector3 currPos,
            Quaternion prevRot,
            Quaternion currRot,
            float alpha,
            bool skipInterpolation
        )
        {
            // 瞬移 切人 將視覺節點硬切到最新邏輯位置與朝向 這底避免跨距離滑動殘影
            if(skipInterpolation)
            {
                transform.SetPositionAndRotation(currPos, currRot);
                return;
            }

            // 位置 線性插值
            Vector3 renderPos = Vector3.Lerp(prevPos, currPos, alpha);
        
            // 旋轉 球面線性插值
            Quaternion renderRot = Quaternion.Slerp(prevRot, currRot, alpha);

            // 【關鍵技巧：以世界空間直接覆寫視覺子節點】
            // 雖然父物件 PlayerRoot 的座標仍停留在 60Hz 離散步進點（currPos），
            // 但對子節點 VisualRoot 直接設定世界空間的 renderPos / renderRot，
            // Unity 會自動反算出正確的 localPosition / localRotation 抵消父物件的 60Hz 階梯跳動，
            // 進而在不影響底層物理碰撞體（CharacterController）的前提下，呈現完全平滑的視覺移動。
            transform.SetPositionAndRotation(renderPos, renderRot);
        }
    }
}