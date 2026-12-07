using System;

namespace QuickAI
{
    internal sealed class WordDeck
    {
        private static readonly string[] Entries = {
            "adapt  ·  v. 适应", "adjust  ·  v. 调整", "afford  ·  v. 负担得起",
            "anticipate  ·  v. 预料", "arrange  ·  v. 安排", "assess  ·  v. 评估",
            "assume  ·  v. 假定", "attempt  ·  v. 尝试", "clarify  ·  v. 澄清",
            "combine  ·  v. 结合", "confirm  ·  v. 确认", "consult  ·  v. 咨询",
            "convince  ·  v. 使信服", "cope  ·  v. 应对", "decline  ·  v. 谢绝",
            "deserve  ·  v. 值得", "determine  ·  v. 确定", "distinguish  ·  v. 区分",
            "emerge  ·  v. 出现", "enable  ·  v. 使能够", "encourage  ·  v. 鼓励",
            "ensure  ·  v. 确保", "establish  ·  v. 建立", "estimate  ·  v. 估算",
            "evaluate  ·  v. 评价", "examine  ·  v. 检查", "expand  ·  v. 扩大",
            "explore  ·  v. 探索", "handle  ·  v. 处理", "identify  ·  v. 识别",
            "ignore  ·  v. 忽视", "indicate  ·  v. 表明", "intend  ·  v. 打算",
            "interpret  ·  v. 解读", "involve  ·  v. 涉及", "justify  ·  v. 证明合理",
            "maintain  ·  v. 维持", "negotiate  ·  v. 协商", "obtain  ·  v. 获得",
            "occur  ·  v. 发生", "overcome  ·  v. 克服", "persuade  ·  v. 说服",
            "predict  ·  v. 预测", "preserve  ·  v. 保存", "prevent  ·  v. 防止",
            "proceed  ·  v. 继续进行", "propose  ·  v. 提议", "pursue  ·  v. 追求",
            "recognize  ·  v. 认出", "recommend  ·  v. 推荐", "recover  ·  v. 恢复",
            "reflect  ·  v. 反映", "reject  ·  v. 拒绝", "resolve  ·  v. 解决",
            "respond  ·  v. 回应", "retain  ·  v. 保留", "reveal  ·  v. 揭示",
            "simplify  ·  v. 简化", "specify  ·  v. 明确说明", "tackle  ·  v. 着手处理",
            "tolerate  ·  v. 容忍", "transfer  ·  v. 转移", "withdraw  ·  v. 撤回",

            "alternative  ·  n. 替代方案", "approach  ·  n. 方法", "aspect  ·  n. 方面",
            "attitude  ·  n. 态度", "authority  ·  n. 权威", "awareness  ·  n. 意识",
            "barrier  ·  n. 障碍", "basis  ·  n. 依据", "benefit  ·  n. 好处",
            "budget  ·  n. 预算", "capacity  ·  n. 容量", "category  ·  n. 类别",
            "concern  ·  n. 担忧", "confidence  ·  n. 信心", "conflict  ·  n. 冲突",
            "consequence  ·  n. 后果", "context  ·  n. 语境", "deadline  ·  n. 截止日期",
            "demand  ·  n. 需求", "emphasis  ·  n. 重点", "evidence  ·  n. 证据",
            "exception  ·  n. 例外", "expense  ·  n. 费用", "extent  ·  n. 程度",
            "factor  ·  n. 因素", "feature  ·  n. 特征", "feedback  ·  n. 反馈",
            "impact  ·  n. 影响", "insight  ·  n. 洞察", "measure  ·  n. 措施",
            "objective  ·  n. 目标", "occasion  ·  n. 场合", "option  ·  n. 选项",
            "outcome  ·  n. 结果", "outline  ·  n. 提纲", "pattern  ·  n. 模式",
            "permission  ·  n. 许可", "perspective  ·  n. 视角", "preference  ·  n. 偏好",
            "principle  ·  n. 原则", "priority  ·  n. 优先事项", "procedure  ·  n. 步骤",
            "proposal  ·  n. 提议", "reference  ·  n. 参考资料", "resource  ·  n. 资源",
            "routine  ·  n. 惯例", "scope  ·  n. 范围", "strategy  ·  n. 策略",
            "survey  ·  n. 调查", "tendency  ·  n. 倾向", "trend  ·  n. 趋势",

            "accurate  ·  adj. 准确的", "adequate  ·  adj. 足够的", "anxious  ·  adj. 焦虑的",
            "apparent  ·  adj. 明显的", "appropriate  ·  adj. 适当的", "available  ·  adj. 可用的",
            "brief  ·  adj. 简短的", "capable  ·  adj. 有能力的", "cautious  ·  adj. 谨慎的",
            "complex  ·  adj. 复杂的", "confident  ·  adj. 自信的", "consistent  ·  adj. 一致的",
            "convenient  ·  adj. 方便的", "crucial  ·  adj. 关键的", "distinct  ·  adj. 不同的",
            "diverse  ·  adj. 多样的", "efficient  ·  adj. 高效的", "essential  ·  adj. 必不可少的",
            "flexible  ·  adj. 灵活的", "frequent  ·  adj. 频繁的", "genuine  ·  adj. 真诚的",
            "initial  ·  adj. 最初的", "logical  ·  adj. 合乎逻辑的", "minor  ·  adj. 次要的",
            "moderate  ·  adj. 适度的", "mutual  ·  adj. 相互的", "optional  ·  adj. 可选的",
            "permanent  ·  adj. 永久的", "practical  ·  adj. 实用的", "precise  ·  adj. 精确的",
            "previous  ·  adj. 先前的", "realistic  ·  adj. 切合实际的", "relevant  ·  adj. 相关的",
            "reliable  ·  adj. 可靠的", "specific  ·  adj. 具体的", "sufficient  ·  adj. 充足的",
            "temporary  ·  adj. 临时的", "typical  ·  adj. 典型的", "urgent  ·  adj. 紧迫的",

            "barely  ·  adv. 勉强", "constantly  ·  adv. 不断地", "currently  ·  adv. 目前",
            "eventually  ·  adv. 最终", "frequently  ·  adv. 频繁地", "gradually  ·  adv. 逐渐地",
            "largely  ·  adv. 在很大程度上", "meanwhile  ·  adv. 与此同时", "otherwise  ·  adv. 否则",
            "properly  ·  adv. 妥善地", "roughly  ·  adv. 大约", "steadily  ·  adv. 稳步地"
        };

        private readonly string[] deck = (string[])Entries.Clone();
        private readonly Random random = new Random(Guid.NewGuid().GetHashCode());
        private int index = Entries.Length;
        private string previous;

        internal string Next()
        {
            if (index == deck.Length)
            {
                for (int i = deck.Length - 1; i > 0; i--) Swap(i, random.Next(i + 1));
                if (deck[0] == previous) Swap(0, random.Next(1, deck.Length));
                index = 0;
            }
            previous = deck[index++];
            return previous;
        }

        private void Swap(int a, int b)
        {
            string saved = deck[a];
            deck[a] = deck[b];
            deck[b] = saved;
        }
    }
}
