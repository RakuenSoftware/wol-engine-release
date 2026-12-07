using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Wol.Engine.Flow;

namespace Wol.Engine.Combat;

public sealed partial class CommandExecutor<TWorld,TCommand> where TWorld:class where TCommand:struct
{
    /// <summary>Compile a synchronous decision to native code. Authored labels, JSON and edge tables are load-time data only.</summary>
    public static Func<TWorld,CommandResult> CompileSynchronous(JsonElement source,IFlowBindings<TWorld,TCommand> bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        if (!RuntimeFeature.IsDynamicCodeSupported) throw new PlatformNotSupportedException("Compiled synchronous combat decisions require native dynamic-code support.");
        foreach (var property in source.EnumerateObject())
            if (property.Name is not ("id" or "entry" or "nodes" or "when" or "enter" or "on_end" or "auto_start" or "repeatable" or "journal_transitions" or "journal_lifecycle" or "source")) throw new ArgumentException("Unsupported synchronous decision property: "+property.Name);
        string id=source.GetProperty("id").GetString()!;var nodes=source.GetProperty("nodes");
        var labels=new Dictionary<string,LabelTarget>(StringComparer.Ordinal);
        foreach (var node in nodes.EnumerateObject())
        {
            if (!labels.TryAdd(node.Name,Expression.Label(node.Name))) throw new ArgumentException("A synchronous decision contains duplicate labels.");
            foreach (var property in node.Value.EnumerateObject()) if (property.Name!="transitions") throw new ArgumentException("Unsupported synchronous decision node property: "+property.Name);
        }
        string entry=source.GetProperty("entry").GetString()!;
        if (!labels.TryGetValue(entry,out var start)) throw new ArgumentException("The synchronous decision entry is missing.");
        var world=Expression.Parameter(typeof(TWorld),"world");var fuel=Expression.Variable(typeof(int),"remaining");
        var completed=Expression.Label("complete");var result=Expression.Label(typeof(CommandResult),"result");
        var expressions=new List<Expression>();var failure=new CommandResult(false,"Synchronous combat decision exceeded its execution budget: "+id);
        if (source.TryGetProperty("when",out var eligible)) expressions.Add(Expression.IfThen(Expression.Not(Expression.Invoke(Expression.Constant(bindings.BindCondition(eligible)),world)),Expression.Return(result,Expression.Constant(new CommandResult(false,"Synchronous combat decision is not eligible: "+id)))));
        expressions.Add(Expression.Assign(fuel,Expression.Constant(MaximumSteps)));
        if (source.TryGetProperty("enter",out var entryEffects)) foreach (var effect in entryEffects.EnumerateArray()) expressions.Add(Expression.Invoke(Expression.Constant(bindings.BindEffect(effect)),world));
        expressions.Add(Expression.Goto(start));
        foreach (var node in nodes.EnumerateObject())
        {
            expressions.Add(Expression.Label(labels[node.Name]));
            expressions.Add(Expression.IfThen(Expression.LessThanOrEqual(Expression.PostDecrementAssign(fuel),Expression.Constant(0)),Expression.Return(result,Expression.Constant(failure))));
            var edges=node.Value.GetProperty("transitions");
            if (edges.GetArrayLength()==0) throw new ArgumentException("A synchronous combat decision cannot park or wait.");
            foreach (var edge in edges.EnumerateArray())
            {
                foreach (var property in edge.EnumerateObject())
                    if (property.Name is not ("automatic" or "when" or "effects" or "to" or "end" or "source")) throw new ArgumentException("Unsupported synchronous decision edge property: "+property.Name);
                if (!edge.TryGetProperty("automatic",out var automatic) || !automatic.GetBoolean()) throw new ArgumentException("A synchronous combat decision cannot await an action.");
                bool jumps=edge.TryGetProperty("to",out var destination),ends=edge.TryGetProperty("end",out var ending);
                if (jumps==ends) throw new ArgumentException("A synchronous decision edge requires exactly one destination or ending.");
                var operations=new List<Expression>();
                if (edge.TryGetProperty("effects",out var effects)) foreach (var effect in effects.EnumerateArray()) operations.Add(Expression.Invoke(Expression.Constant(bindings.BindEffect(effect)),world));
                if (jumps)
                {
                    if (!labels.TryGetValue(destination.GetString()!,out var target)) throw new ArgumentException("A synchronous decision targets a missing label.");
                    operations.Add(Expression.Goto(target));
                }
                else
                {
                    if (ending.ValueKind!=JsonValueKind.String || ending.GetString()!="complete") throw new ArgumentException("Unsupported synchronous decision ending.");
                    operations.Add(Expression.Goto(completed));
                }
                var block=Expression.Block(operations);
                expressions.Add(edge.TryGetProperty("when",out var condition)?Expression.IfThen(Expression.Invoke(Expression.Constant(bindings.BindCondition(condition)),world),block):block);
            }
            expressions.Add(Expression.Return(result,Expression.Constant(new CommandResult(false,"No synchronous combat decision clause matched: "+id))));
        }
        expressions.Add(Expression.Label(completed));
        if (source.TryGetProperty("on_end",out var endEffects)) foreach (var effect in endEffects.EnumerateArray()) expressions.Add(Expression.Invoke(Expression.Constant(bindings.BindEffect(effect)),world));
        expressions.Add(Expression.Label(result,Expression.Constant(CommandResult.Success)));
        return Expression.Lambda<Func<TWorld,CommandResult>>(Expression.Block(new[]{fuel},expressions),world).Compile();
    }
}
