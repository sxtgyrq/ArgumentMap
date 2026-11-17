namespace ArgumentMap.Contracts;

public sealed class InvalidLogicalNodeRelationException(string code):InvalidOperationException($"LN8 {code} 的值只能为 {LogicalNodeRelationRules.OptionsDescription}，逻辑语言自动生成：¬ 对应 ¬(?)，其他符号与值完全一致。");

// LN8 describes a relation, unary negation or set delimiter drawn by the user. It does not discover endpoints,
// execute implication or change Cross passage settings.
public static class LogicalNodeRelationRules
{
    public const string Equality="=",Implication="→",Equivalence="↔",Negation="¬",Superset="⊇",ProperSuperset="⊋",Subset="⊆",ProperSubset="⊊";
    public const string SetOpen="{",SetClose="}";
    public const string NegationExpression="¬(?)";
    public const string OptionsDescription="=（等同）、→（蕴含）、↔（等价）、¬（非 / NOT）、⊇（包含）、⊋（真包含）、⊆（包含于）、⊊（真包含于）、{（集合左括号）或 }（集合右括号）";
    public static bool ValidValue(string? value)=>value is Equality or Implication or Equivalence or Negation or Superset or ProperSuperset or Subset or ProperSubset or SetOpen or SetClose;
    public static string Expression(string value)=>value==Negation?NegationExpression:value;
    public static void EnsureValid(IEnumerable<LogicalNodeSnapshot> nodes)
    {
        foreach(var node in nodes)
            if(node.SideLength==8&&(!ValidValue(node.Properties.Value)||node.Properties.LogicLanguage!=Expression(node.Properties.Value)))throw new InvalidLogicalNodeRelationException(node.Code);
    }
}
