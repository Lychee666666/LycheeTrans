using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SnapTrans.Services;

public sealed class AcademicTerm
{
    public string Term { get; set; } = "";
    public string Translation { get; set; } = "";
    public string Domain { get; set; } = "general";
}

/// <summary>
/// Built-in + user-importable academic terminology glossary (Zhiyun-grade domain accuracy).
/// Covers CS/AI, Bio/Med, Physics/Engineering, Math/Stats, Econ/Finance, and Chemistry/Materials.
/// </summary>
public sealed class AcademicGlossaryService
{
    private readonly string _customPath;
    private readonly List<AcademicTerm> _builtin = new();
    private List<AcademicTerm> _custom = new();

    public int CustomTermCount => _custom.Count;
    public int TotalTermCount => _builtin.Count + _custom.Count;

    public AcademicGlossaryService()
    {
        _customPath = Path.Combine(SettingsService.DataDir, "academic_glossary_custom.json");
        SeedBuiltinTerms();
        LoadCustomTerms();
    }

    public List<AcademicTerm> MatchTerms(string text, string domain = "general", int maxTerms = 14)
    {
        if (string.IsNullOrWhiteSpace(text)) return new List<AcademicTerm>();

        var pool = _custom.Concat(_builtin)
            .Where(t => domain == "general" || t.Domain == "general" || t.Domain.Equals(domain, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(t => t.Term.Length);

        var matched = new List<AcademicTerm>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in pool)
        {
            if (string.IsNullOrWhiteSpace(item.Term) || !seen.Add(item.Term)) continue;
            var pattern = $@"\b{Regex.Escape(item.Term)}\b";
            if (Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase))
            {
                matched.Add(item);
                if (matched.Count >= maxTerms) break;
            }
        }
        return matched;
    }

    public (int Added, string Message) ImportGlossaryFile(string filePath, string domain = "general")
    {
        if (!File.Exists(filePath)) return (0, "文件不存在");
        try
        {
            var ext = Path.GetExtension(filePath).ToLowerInvariant();
            var imported = new List<AcademicTerm>();
            var content = File.ReadAllText(filePath, Encoding.UTF8);

            if (ext == ".json")
            {
                using var doc = JsonDocument.Parse(content);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in doc.RootElement.EnumerateObject())
                    {
                        if (p.Value.ValueKind == JsonValueKind.String)
                            imported.Add(new AcademicTerm { Term = p.Name.Trim(), Translation = p.Value.GetString()?.Trim() ?? "", Domain = domain });
                    }
                }
                else if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in doc.RootElement.EnumerateArray())
                    {
                        if (el.ValueKind != JsonValueKind.Object) continue;
                        var term = el.TryGetProperty("term", out var t) ? t.GetString() : (el.TryGetProperty("en", out var e) ? e.GetString() : "");
                        var tr = el.TryGetProperty("translation", out var m) ? m.GetString() : (el.TryGetProperty("zh", out var z) ? z.GetString() : "");
                        if (!string.IsNullOrWhiteSpace(term) && !string.IsNullOrWhiteSpace(tr))
                            imported.Add(new AcademicTerm { Term = term.Trim(), Translation = tr.Trim(), Domain = domain });
                    }
                }
            }
            else
            {
                foreach (var raw in content.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var line = raw.Trim();
                    if (string.IsNullOrEmpty(line) || line.StartsWith("#")) continue;
                    string[] parts = line.Contains('\t') ? line.Split('\t', 2)
                        : (line.Contains(',') ? line.Split(',', 2)
                        : (line.Contains('=') ? line.Split('=', 2) : Array.Empty<string>()));
                    if (parts.Length == 2)
                    {
                        var term = parts[0].Trim().Trim('"');
                        var tr = parts[1].Trim().Trim('"');
                        if (!string.IsNullOrWhiteSpace(term) && !string.IsNullOrWhiteSpace(tr) && !term.Equals("term", StringComparison.OrdinalIgnoreCase))
                            imported.Add(new AcademicTerm { Term = term, Translation = tr, Domain = domain });
                    }
                }
            }

            if (imported.Count == 0)
                return (0, "未能识别有效术语（支持 CSV/TSV/TXT 每行「英文术语,中文译名」或 JSON 键值对）");

            var map = _custom.ToDictionary(x => x.Term, x => x, StringComparer.OrdinalIgnoreCase);
            foreach (var item in imported) map[item.Term] = item;
            _custom = map.Values.ToList();
            SaveCustomTerms();
            return (imported.Count, $"✅ 成功导入 {imported.Count} 条专业术语（当前术语库共 {TotalTermCount} 条）");
        }
        catch (Exception ex)
        {
            return (0, $"导入失败：{ex.Message}");
        }
    }

    private void LoadCustomTerms()
    {
        try
        {
            if (File.Exists(_customPath))
            {
                var loaded = JsonSerializer.Deserialize<List<AcademicTerm>>(File.ReadAllText(_customPath));
                if (loaded != null) _custom = loaded;
            }
        }
        catch { }
    }

    private void SaveCustomTerms()
    {
        try
        {
            Directory.CreateDirectory(SettingsService.DataDir);
            File.WriteAllText(_customPath, JsonSerializer.Serialize(_custom, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    private void Add(string domain, params (string Term, string Tr)[] items)
    {
        foreach (var (t, tr) in items)
            _builtin.Add(new AcademicTerm { Domain = domain, Term = t, Translation = tr });
    }

    private void SeedBuiltinTerms()
    {
        // 1. General Academic Paper Writing
        Add("general",
            ("state-of-the-art", "最先进水平 (SOTA)"),
            ("ablation study", "消融实验"),
            ("ablation studies", "消融实验"),
            ("baseline", "基线方法 / 基准模型"),
            ("benchmark", "基准测试 / 评估基准"),
            ("empirical", "实证的 / 经验性的"),
            ("heuristic", "启发式方法"),
            ("hypothesis", "假设"),
            ("methodology", "方法论 / 研究方法"),
            ("quantitative", "定量的"),
            ("qualitative", "定性的"),
            ("robustness", "鲁棒性 / 稳健性"),
            ("scalability", "可扩展性"),
            ("trade-off", "权衡 / 折中"),
            ("supplementary material", "补充材料"),
            ("case study", "案例研究"),
            ("ground truth", "真实标签 / 真值"),
            ("p-value", "p 值（显著性水平）"),
            ("statistically significant", "具有统计学显著性"),
            ("confidence interval", "置信区间"),
            ("standard deviation", "标准差"),
            ("correlation", "相关性"),
            ("causality", "因果关系"),
            ("paradigm", "范式"),
            ("framework", "框架"),
            ("bottleneck", "瓶颈"),
            ("overhead", "开销"),
            ("throughput", "吞吐量"),
            ("latency", "延迟"),
            ("granularity", "粒度"),
            ("convergence", "收敛"),
            ("divergence", "发散 / 散度"),
            ("residual", "残差"),
            ("regularization", "正则化"),
            ("optimization", "优化"),
            ("formulation", "形式化表述 / 公式推导"),
            ("pipeline", "流水线 / 处理流程"),
            ("protocol", "协议 / 实验方案"),
            ("outperform", "性能优于")
        );

        // 2. Computer Science & AI / ML
        Add("cs",
            ("self-attention", "自注意力机制"),
            ("cross-attention", "交叉注意力机制"),
            ("attention mechanism", "注意力机制"),
            ("transformer", "Transformer 架构"),
            ("large language model", "大语言模型 (LLM)"),
            ("fine-tuning", "微调"),
            ("pre-training", "预训练"),
            ("zero-shot", "零样本"),
            ("few-shot", "少样本"),
            ("chain-of-thought", "思维链 (CoT)"),
            ("prompt engineering", "提示词工程"),
            ("embedding", "嵌入向量 / 词嵌入"),
            ("latent space", "潜在空间 / 隐空间"),
            ("feature extraction", "特征提取"),
            ("representation learning", "表征学习"),
            ("backpropagation", "反向传播"),
            ("gradient descent", "梯度下降"),
            ("loss function", "损失函数"),
            ("objective function", "目标函数"),
            ("overfitting", "过拟合"),
            ("underfitting", "欠拟合"),
            ("generalization", "泛化能力"),
            ("hyperparameter", "超参数"),
            ("epoch", "训练轮次 (Epoch)"),
            ("batch size", "批大小 (Batch Size)"),
            ("learning rate", "学习率"),
            ("inference", "推理"),
            ("quantization", "量化"),
            ("distillation", "知识蒸馏"),
            ("pruning", "剪枝"),
            ("diffusion model", "扩散模型"),
            ("reinforcement learning", "强化学习"),
            ("contrastive learning", "对比学习"),
            ("multi-modal", "多模态"),
            ("multimodal", "多模态"),
            ("tokenization", "分词 / 词元化"),
            ("hallucination", "幻觉（模型编造）"),
            ("downstream task", "下游任务"),
            ("end-to-end", "端到端"),
            ("backbone", "主干网络"),
            ("convolutional neural network", "卷积神经网络"),
            ("recurrent neural network", "循环神经网络"),
            ("graph neural network", "图神经网络"),
            ("precision", "精确率"),
            ("recall", "召回率"),
            ("f1-score", "F1 分数"),
            ("perplexity", "困惑度 (PPL)"),
            ("dropout", "随机失活 (Dropout)"),
            ("normalization", "归一化"),
            ("layer normalization", "层归一化"),
            ("batch normalization", "批归一化"),
            ("skip connection", "跳跃连接 / 残差连接"),
            ("hypergraph", "超图"),
            ("federated learning", "联邦学习"),
            ("differential privacy", "差分隐私"),
            ("edge computing", "边缘计算"),
            ("concurrency", "并发"),
            ("deadlock", "死锁")
        );

        // 3. Biology & Medicine
        Add("bio",
            ("in vivo", "体内实验"),
            ("in vitro", "体外实验"),
            ("in silico", "计算机模拟"),
            ("cohort", "队列（研究人群）"),
            ("placebo", "安慰剂"),
            ("randomized controlled trial", "随机对照试验 (RCT)"),
            ("meta-analysis", "荟萃分析 / Meta 分析"),
            ("biomarker", "生物标志物"),
            ("assay", "测定 / 检测实验"),
            ("gene expression", "基因表达"),
            ("transcription", "转录"),
            ("translation", "翻译（蛋白质合成）"),
            ("apoptosis", "细胞凋亡"),
            ("autophagy", "细胞自噬"),
            ("proliferation", "增殖"),
            ("metastasis", "转移（肿瘤）"),
            ("pathogenesis", "发病机制"),
            ("prognosis", "预后"),
            ("etiology", "病因学"),
            ("phenotype", "表型"),
            ("genotype", "基因型"),
            ("mutation", "突变"),
            ("pathway", "信号通路"),
            ("receptor", "受体"),
            ("ligand", "配体"),
            ("antibody", "抗体"),
            ("antigen", "抗原"),
            ("cytokine", "细胞因子"),
            ("inflammation", "炎症"),
            ("homeostasis", "稳态"),
            ("metabolism", "代谢"),
            ("toxicity", "毒性"),
            ("efficacy", "疗效 / 有效性"),
            ("dosage", "剂量"),
            ("adverse event", "不良事件"),
            ("control group", "对照组"),
            ("intervention", "干预措施"),
            ("sequencing", "测序"),
            ("single-cell", "单细胞"),
            ("proteomics", "蛋白质组学"),
            ("genomics", "基因组学")
        );

        // 4. Physics, Math & Engineering
        Add("phys",
            ("eigenvalue", "特征值"),
            ("eigenvector", "特征向量"),
            ("manifold", "流形"),
            ("stochastic", "随机的"),
            ("deterministic", "确定性的"),
            ("asymptotic", "渐近的"),
            ("boundary condition", "边界条件"),
            ("finite element", "有限元"),
            ("differential equation", "微分方程"),
            ("fourier transform", "傅里叶变换"),
            ("topology", "拓扑结构"),
            ("entropy", "熵"),
            ("thermodynamics", "热力学"),
            ("quantum entanglement", "量子纠缠"),
            ("superconductivity", "超导性"),
            ("semiconductor", "半导体"),
            ("spectroscopy", "光谱学"),
            ("diffraction", "衍射"),
            ("interference", "干涉"),
            ("resonance", "共振 / 谐振"),
            ("impedance", "阻抗"),
            ("signal-to-noise ratio", "信噪比 (SNR)"),
            ("modulation", "调制"),
            ("kinematics", "运动学"),
            ("fluid dynamics", "流体动力学"),
            ("tensile strength", "抗拉强度"),
            ("fatigue", "材料疲劳"),
            ("actuator", "执行器"),
            ("closed-loop", "闭环控制")
        );

        // 5. Economics & Finance
        Add("econ",
            ("macroeconomics", "宏观经济学"),
            ("microeconomics", "微观经济学"),
            ("econometrics", "计量经济学"),
            ("endogeneity", "内生性"),
            ("instrumental variable", "工具变量 (IV)"),
            ("difference-in-differences", "双重差分法 (DID)"),
            ("panel data", "面板数据"),
            ("heteroscedasticity", "异方差性"),
            ("elasticity", "弹性"),
            ("equilibrium", "均衡"),
            ("marginal utility", "边际效用"),
            ("opportunity cost", "机会成本"),
            ("moral hazard", "道德风险"),
            ("adverse selection", "逆向选择"),
            ("asymmetric information", "信息不对称"),
            ("volatility", "波动率"),
            ("liquidity", "流动性"),
            ("arbitrage", "套利"),
            ("hedging", "对冲"),
            ("portfolio", "投资组合"),
            ("monetary policy", "货币政策"),
            ("fiscal policy", "财政政策"),
            ("inflation", "通货膨胀"),
            ("recession", "经济衰退")
        );

        // 6. Chemistry & Materials
        Add("chem",
            ("catalyst", "催化剂"),
            ("catalysis", "催化作用"),
            ("synthesis", "合成"),
            ("polymer", "聚合物 / 高分子"),
            ("nanoparticle", "纳米颗粒"),
            ("substrate", "底物 / 基底"),
            ("oxidation", "氧化反应"),
            ("reduction", "还原反应"),
            ("electrochemistry", "电化学"),
            ("adsorption", "吸附"),
            ("desorption", "脱附"),
            ("crystallinity", "结晶度"),
            ("morphology", "形貌"),
            ("bandgap", "带隙"),
            ("photocatalysis", "光催化"),
            ("hydrothermal", "水热法"),
            ("solvent", "溶剂"),
            ("reagent", "试剂"),
            ("yield", "产率"),
            ("selectivity", "选择性")
        );
    }
}
