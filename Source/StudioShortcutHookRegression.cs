using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using GT7GarageStudio;

// Pure event queues: no hook object, global keyboard reads, input injection,
// real process lookup, or desktop message pump is used by this executable.
internal static class StudioShortcutHookRegression
{
    private static readonly List<string> report = new List<string>();
    private static int checks;
    private static readonly int[] Keys = {0x76,0x77,0x38,0x39,0x30,0xBD,0xBB};
    private static int Main()
    {
        try
        {
            Check(typeof(StudioShortcutEdgeBuffer).GetMethod("Process",BindingFlags.Instance|BindingFlags.NonPublic).ReturnType==typeof(void),"event observer has no suppression result");
            for(int i=0;i<Keys.Length;i++)TestAction((StudioShortcutAction)i,Keys[i]);
            TestIndependentQueues(); TestAeroKey(); TestFailuresAndIgnoredKeys();
            Log("PASS all "+checks+" studio shortcut event-buffer assertions. No hook, process lookup, or desktop input was used.");return 0;
        }
        catch(Exception error){Log("FAIL "+error);return 1;}
        finally{File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"studio-shortcut-hook-regression-results.txt"),report.ToArray());}
    }
    private static void TestAction(StudioShortcutAction action,int key)
    {
        StudioShortcutEdgeBuffer buffer=new StudioShortcutEdgeBuffer();int permissions=0;bool allowed=true;
        Func<StudioShortcutAction,bool> permit=delegate(StudioShortcutAction incoming){permissions++;if(incoming!=action)throw new InvalidOperationException("wrong permission action");return allowed;};
        StudioShortcutAction mapped;Check(StudioShortcutEdgeBuffer.TryGetAction(key,out mapped)&&mapped==action,"native key maps to expected action: "+action);
        for(int i=0;i<240;i++)buffer.Consume(action,permit);Check(permissions==0,"empty per-frame polling never evaluates foreground permission: "+action);
        buffer.Process(0x100,key,permit);buffer.Process(0x101,key,permit);Check(permissions==1,"short tap evaluates permission only at first keydown: "+action);
        Check(buffer.Consume(action,permit)&&!buffer.Consume(action,permit)&&permissions==2,"short tap is retained and consumed exactly once: "+action);
        buffer.Process(0x100,key,permit);for(int i=0;i<20;i++)buffer.Process(i%2==0?0x100:0x104,key,permit);
        Check(permissions==3 && buffer.Consume(action,permit)&&!buffer.Consume(action,permit),"auto-repeat never loops an action or repeats permission lookup: "+action);buffer.Process(0x101,key,permit);
        allowed=false;buffer.Process(0x100,key,permit);allowed=true;buffer.Process(0x100,key,permit);Check(!buffer.Consume(action,permit),"outside-app held key cannot activate after entering game: "+action);
        allowed=false;buffer.Process(0x101,key,permit);allowed=true;buffer.Process(0x100,key,permit);Check(buffer.Consume(action,permit),"keyup across foreground change rearms next allowed press: "+action);buffer.Process(0x101,key,permit);
        buffer.Process(0x104,key,permit);buffer.Process(0x105,key,permit);allowed=false;Check(!buffer.Consume(action,permit),"foreground loss discards queued action: "+action);allowed=true;Check(!buffer.Consume(action,permit),"returning to game never resurrects a stale action: "+action);
        buffer.Process(0x100,key,permit);buffer.ClearPending();buffer.Process(0x100,key,permit);Check(!buffer.Consume(action,permit),"clearing pending retains held state and suppresses repeat edges: "+action);buffer.Process(0x101,key,permit);
        buffer.Process(0x100,key,permit);buffer.Process(0x101,key,permit);buffer.Process(0x100,key,permit);buffer.Process(0x101,key,permit);Check(buffer.Consume(action,permit)&&buffer.Consume(action,permit)&&!buffer.Consume(action,permit),"two separate fast taps remain two queued edges: "+action);
        buffer.Process(0x100,key,permit);buffer.Reset();buffer.Process(0x100,key,permit);Check(buffer.Consume(action,permit)&&!buffer.Consume(action,permit),"dispose-style reset clears old queue and held state: "+action);buffer.Process(0x101,key,permit);
    }
    private static void TestIndependentQueues()
    {
        StudioShortcutEdgeBuffer buffer=new StudioShortcutEdgeBuffer();Func<StudioShortcutAction,bool> yes=delegate{return true;};
        foreach(int key in Keys)buffer.Process(0x100,key,yes);
        for(int i=Keys.Length-1;i>=0;i--)Check(buffer.Consume((StudioShortcutAction)i,yes),"held keys have independently consumable queues: "+(StudioShortcutAction)i);
        foreach(int key in Keys)buffer.Process(0x100,key,yes);
        foreach(StudioShortcutAction action in Enum.GetValues(typeof(StudioShortcutAction)))Check(!buffer.Consume(action,yes),"one key's activity never rearms another held key: "+action);
        foreach(int key in Keys)buffer.Process(0x101,key,yes);
        foreach(int key in Keys){buffer.Process(0x100,key,yes);buffer.Process(0x101,key,yes);}
        Check(!buffer.Consume(StudioShortcutAction.Activate,delegate{return false;}),"denied F8 consumption clears only the activation queue");
        foreach(StudioShortcutAction action in new StudioShortcutAction[]{StudioShortcutAction.Hud,StudioShortcutAction.Headlamp,StudioShortcutAction.Turn,StudioShortcutAction.Extra,StudioShortcutAction.Hints,StudioShortcutAction.Aero})Check(buffer.Consume(action,yes),"activation focus rejection leaves other action queues independent: "+action);
        for(int i=0;i<100;i++)foreach(int key in Keys){buffer.Process(0x100,key,yes);buffer.Process(0x101,key,yes);}
        foreach(StudioShortcutAction action in Enum.GetValues(typeof(StudioShortcutAction))){int drained=0;while(buffer.Consume(action,yes))drained++;Check(drained==100,"burst taps preserve every distinct edge: "+action);}
        foreach(int key in Keys)buffer.Process(0x100,key,yes);buffer.ClearPending();foreach(StudioShortcutAction action in Enum.GetValues(typeof(StudioShortcutAction)))Check(!buffer.Consume(action,yes),"ClearPending clears all action queues: "+action);
    }
    private static void TestAeroKey()
    {
        StudioShortcutEdgeBuffer buffer=new StudioShortcutEdgeBuffer();Func<StudioShortcutAction,bool> yes=delegate{return true;};StudioShortcutAction mapped;
        Check(StudioShortcutEdgeBuffer.TryGetAction(0xBB,out mapped)&&mapped==StudioShortcutAction.Aero,"physical OEM equals/plus key maps to Aero without modifier dependency");
        buffer.Process(0x100,0xBB,yes);buffer.Process(0x101,0xBB,yes);
        Check(buffer.Consume(StudioShortcutAction.Aero,yes),"plain equals tap activates Aero without Shift");
        buffer.Process(0x100,0x10,yes);buffer.Process(0x100,0xBB,yes);buffer.Process(0x101,0xBB,yes);buffer.Process(0x101,0x10,yes);
        Check(buffer.Consume(StudioShortcutAction.Aero,yes)&&!buffer.Consume(StudioShortcutAction.Aero,yes),"shifted plus face retains the same single Aero edge");
        buffer.Process(0x100,0x6B,yes);buffer.Process(0x101,0x6B,yes);
        Check(!buffer.Consume(StudioShortcutAction.Aero,yes),"numpad Add never activates Aero");
        buffer.Process(0x100,0xBD,yes);buffer.Process(0x101,0xBD,yes);
        Check(buffer.Consume(StudioShortcutAction.Hints,yes)&&!buffer.Consume(StudioShortcutAction.Aero,yes),"OEM minus remains hint toggle and never queues Aero");
    }
    private static void TestFailuresAndIgnoredKeys()
    {
        StudioShortcutEdgeBuffer buffer=new StudioShortcutEdgeBuffer();int calls=0;Func<StudioShortcutAction,bool> fail=delegate{calls++;throw new InvalidOperationException("synthetic predicate failure");};Func<StudioShortcutAction,bool> yes=delegate{return true;};
        foreach(int key in new int[]{0,0x41,0x48,0x78,0x6B,0x6D,0x6A,0x68,0x69,0x60,0x10,0x11}){StudioShortcutAction ignored;Check(!StudioShortcutEdgeBuffer.TryGetAction(key,out ignored),"unrelated key is not mapped: "+key.ToString("X2"));buffer.Process(0x100,key,fail);buffer.Process(0x101,key,fail);}Check(calls==0,"F9, numpad arithmetic and numpad digits never evaluate the predicate");
        buffer.Process(0x102,0x77,fail);buffer.Process(-1,0x77,fail);Check(calls==0,"non-key messages never evaluate the predicate");
        buffer.Process(0x100,0x77,fail);buffer.Process(0x100,0x77,fail);Check(calls==1&&!buffer.Consume(StudioShortcutAction.Activate,fail),"a failed initial foreground check queues nothing and is not repeated by held key");buffer.Process(0x101,0x77,fail);
        buffer.Process(0x100,0x77,yes);buffer.Process(0x101,0x77,yes);Check(!buffer.Consume(StudioShortcutAction.Activate,fail)&&!buffer.Consume(StudioShortcutAction.Activate,yes),"consume predicate failure safely discards the affected queue");
        int saved=calls;Check(!buffer.Consume((StudioShortcutAction)(-1),fail)&&!buffer.Consume((StudioShortcutAction)7,fail)&&calls==saved,"invalid action indices cannot query foreground or consume another queue");
    }
    private static void Check(bool condition,string line){checks++;if(!condition)throw new InvalidOperationException(line);Log("PASS "+line);}
    private static void Log(string line){report.Add(line);Console.WriteLine(line);}
}
