using System.Collections.Generic;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

// BepInEx loads this patcher only from the isolated test directory, before FMOD starts.
public static class SilentAudio
{
    public static IEnumerable<string> TargetDLLs { get { yield return "FMODUnity.dll"; } }
    public static void Patch(AssemblyDefinition assembly){
        var module=assembly.MainModule;
        var core=module.GetType("FMOD.System");
        var studio=module.GetType("FMOD.Studio.System");
        var init=studio.Methods.Single(method=>method.Name=="initialize");
        var getCore=studio.Methods.Single(method=>method.Name=="getCoreSystem");
        var output=core.Methods.Single(method=>method.Name=="setOutput");
        var silent=module.GetType("FMOD.OUTPUTTYPE").Fields.Single(field=>field.Name=="NOSOUND");
        var system=new VariableDefinition(core);init.Body.Variables.Add(system);
        var il=init.Body.GetILProcessor();var first=init.Body.Instructions[0];
        var coreReady=il.Create(OpCodes.Pop);
        var outputReady=il.Create(OpCodes.Pop);
        foreach(var instruction in new[]{
            il.Create(OpCodes.Ldarg_0),il.Create(OpCodes.Ldloca,system),il.Create(OpCodes.Call,getCore),
            il.Create(OpCodes.Dup),il.Create(OpCodes.Brfalse,coreReady),il.Create(OpCodes.Ret),
            coreReady,il.Create(OpCodes.Ldloca,system),il.Create(OpCodes.Ldc_I4,(int)silent.Constant),il.Create(OpCodes.Call,output),
            il.Create(OpCodes.Dup),il.Create(OpCodes.Brfalse,outputReady),il.Create(OpCodes.Ret),outputReady
        })il.InsertBefore(first,instruction);
    }
}
