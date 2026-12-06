// Helper types for the ported checks, copied from CompatShield's tests/shieldtest/Program.cs.
// WarnOnceSite reads this piece's OverloadingStakeLimit.cs instead of CompatShield.cs.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

public sealed class StakePatchStandIn {
    public void Fire(object info) { }
    public void OnDestroy() { }
}

namespace EntityStates { public class FrozenState { } }

public static partial class Program {
    static string StakeSource() => Environment.GetEnvironmentVariable("HLTEST_SOURCE")
        ?? System.IO.Path.Combine(RepoRoot(), "src", "OverloadingStakeLimit.cs");

    public class FakeBlast {
        public struct HitPoint { }
        public static int Ran;
        public static Action<FakeBlast> OnHits;
        public object attacker;
        public int level;
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public void HandleHits(HitPoint[] hits) { Ran++; OnHits?.Invoke(this); }
    }

    public class FakeStaticBlast { public struct HitPoint { } public static void HandleHits(HitPoint[] hits) { } }

    public class FakeNoHitPointBlast { public void HandleHits(int[] hits) { } }

    sealed class NamedType : TypeDelegator {
        readonly string name; public NamedType(string n) : base(typeof(object)) { name = n; }
        public override string FullName => name;
    }

    sealed class FakeMethod : MethodInfo {
        readonly string name; readonly Type declaring;
        public FakeMethod(string n, Type d = null) { name = n; declaring = d ?? typeof(Program); }
        public override string Name => name;
        public override Type DeclaringType => declaring;
        public override Type ReflectedType => declaring;
        public override RuntimeMethodHandle MethodHandle => throw new NotSupportedException();
        public override MethodAttributes Attributes => MethodAttributes.Static;
        public override ICustomAttributeProvider ReturnTypeCustomAttributes => throw new NotSupportedException();
        public override MethodInfo GetBaseDefinition() => this;
        public override object[] GetCustomAttributes(bool inherit) => new object[0];
        public override object[] GetCustomAttributes(Type t, bool inherit) => new object[0];
        public override MethodImplAttributes GetMethodImplementationFlags() => MethodImplAttributes.IL;
        public override ParameterInfo[] GetParameters() => new ParameterInfo[0];
        public override object Invoke(object obj, BindingFlags f, Binder b, object[] p, System.Globalization.CultureInfo c) => throw new NotSupportedException();
        public override bool IsDefined(Type t, bool inherit) => false;
    }

    sealed class FakeSummonResult { }

    sealed class FakeSummonTarget {
        public int runs;
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public FakeSummonResult Perform() { runs++; return new FakeSummonResult(); }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public void SpawnBodyHere() { runs++; }
    }

    static bool NoByNameLookups(Type owner,string method) {
        using(var m=Mono.Cecil.ModuleDefinition.ReadModule(owner.Assembly.Location)){var t=m.GetType(owner.FullName);if(t==null)return false;
            var ms=t.Methods.Concat(t.NestedTypes.SelectMany(n=>n.Methods)).Where(x=>x.HasBody&&(x.Name==method||x.Name.Contains("<"+method+">"))).ToList();if(ms.Count==0)return false;
            var bad=new HashSet<string>{"GetField","GetFields","GetMethod","GetMethods","GetProperty","GetProperties","GetNestedType","GetMember","Parse"};
            return !ms.SelectMany(x=>x.Body.Instructions).Any(i=>i.Operand is Mono.Cecil.MethodReference r&&((bad.Contains(r.Name)&&(r.DeclaringType.FullName=="System.Type"||r.DeclaringType.FullName=="System.Enum"))||(r.Name=="GetType"&&r.Parameters.Count>0&&(r.DeclaringType.FullName=="System.Reflection.Assembly"||r.DeclaringType.FullName=="System.Type"))));}
    }

    static bool WarnOnceSite(string key,string phrase) {
        var lines=System.IO.File.ReadAllText(StakeSource()).Split('\n');string call="WarnOnce(\""+key+"\"";
        return lines.Count(x=>x.Contains(call))==1&&lines.Any(x=>x.Contains(phrase))&&lines.Where(x=>x.Contains(phrase)).All(x=>x.Contains(call));
    }
}
