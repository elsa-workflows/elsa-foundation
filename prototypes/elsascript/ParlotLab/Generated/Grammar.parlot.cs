using System;
using System.Linq;
using Parlot.Fluent;
using static Parlot.Fluent.Parsers;
#if !FLUENT
using Parlot.SourceGenerator;
#endif

namespace Lab;

#if FLUENT
public static class Fluent
{
#else
public static partial class Generated
{
    [GenerateParser(nameof(TryParse))]
#endif
    public static Parser<Site> Build()
    {
        var id = Terms.Identifier().Then((ctx, start, end, text) => new Site(text.ToString(), start, end, Array.Empty<Site>()));
        var number = Terms.Number<long>(NumberOptions.Integer)
            .And(ZeroOrOne(Literals.Text("ms").Or(Literals.Text("s")).Or(Literals.Text("m"))))
            .Then((ctx, start, end, value) => new Site(value.Item1.ToString() + string.Concat(value.Item2), start, end, Array.Empty<Site>()));
        var member = id.AndSkip(Terms.Char('.')).And(id)
            .Then((ctx, start, end, pair) => new Site(pair.Item1.Name + "." + pair.Item2.Name, start, end, Array.Empty<Site>()));
        var field = id.AndSkip(Terms.Char(':')).And(number).Then(pair => pair.Item2);
        var record = Terms.Char('{').SkipAnd(Separated(Terms.Char(','), field)).AndSkip(Terms.Char('}'))
            .Then((ctx, start, end, fields) => new Site("{}", start, end, fields.ToArray()));
        var argument = record.Or(number).Or(member).Or(id);
        var call = id.AndSkip(Terms.Char('(')).And(argument).AndSkip(Terms.Char(')'))
            .Then((ctx, start, end, pair) => new Site(pair.Item1.Name, start, end, new[] { pair.Item2 }));
        var body = Terms.Char('{').SkipAnd(OneOrMany(call.AndSkip(ZeroOrOne(Terms.Char(';'))))).AndSkip(Terms.Char('}'));
        var block = call.And(body).And(ZeroOrOne(id.SkipAnd(body)))
            .Then((ctx, start, end, parts) => new Site("block", start, end,
                new[] { parts.Item1 }.Concat(parts.Item2).Concat(parts.Item3.SelectMany(s => s)).ToArray()));
        var unit = block.Or(call).AndSkip(ZeroOrOne(Terms.Char(';')));
        return Terms.Text("workflow").SkipAnd(id).AndSkip(Terms.Char('(')).AndSkip(Terms.Char(')'))
            .AndSkip(Terms.Char('{')).And(OneOrMany(unit)).AndSkip(Terms.Char('}'))
            .Then((ctx, start, end, pair) => new Site(pair.Item1.Name, start, end, pair.Item2.ToArray())).Eof();
    }
}
