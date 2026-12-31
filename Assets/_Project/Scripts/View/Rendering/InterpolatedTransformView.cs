using UnityEngine;

namespace Project.View.Rendering
{
    /// <summary>
    /// 表現層高刷防抖渲染插值元件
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

            transform.SetPositionAndRotation(renderPos, renderRot);
        }
    }
}