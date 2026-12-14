using System;
using System.Collections.Generic;
using System.IO;
using GT7GarageStudio;

// Pure state policy. No forms, hooks, foreground calls or game process access.
internal static class OverlayPresentationPolicyRegression
{
    private static readonly List<string> report=new List<string>();
    private static int checks;
    private static int Main()
    {
        try
        {
            // Bits: connected, foreground, busy, faulted, closing. Exactly state3
            // is present and ready; every other state has a blocking condition.
            for(int state=0;state<32;state++)
                Check(OverlayPresentationPolicy.ShouldShow((state&1)!=0,(state&2)!=0,(state&4)!=0,(state&8)!=0,(state&16)!=0)==(state==3),"presentation truth-table state "+state);
            Check(!OverlayPresentationPolicy.ShouldShow(false,true,false,false,false),"offline panel shows no game overlay");
            Check(OverlayPresentationPolicy.ShouldShow(true,true,false,false,false),"successful connection shows hints before any F8 or F9 activation");
            Check(!OverlayPresentationPolicy.ShouldShow(true,false,false,false,false),"switching to another app hides hints");
            Check(OverlayPresentationPolicy.ShouldShow(true,true,false,false,false),"returning to GT7 shows hints again");
            Check(!OverlayPresentationPolicy.ShouldShow(true,true,true,false,false),"busy transition suppresses presentation");
            Check(OverlayPresentationPolicy.ShouldShow(true,true,false,false,false),"ending busy state restores hints");
            Check(!OverlayPresentationPolicy.ShouldShow(true,true,false,true,false),"failed recovery hides hints while retaining session");
            Check(OverlayPresentationPolicy.ShouldShow(true,true,false,false,false),"successful recovery restores hints even with the native HUD restored");
            Check(!OverlayPresentationPolicy.ShouldShow(true,true,false,false,true),"closing hides hints before disconnect");
            Check(!OverlayPresentationPolicy.ShouldShow(false,true,false,false,false),"completed disconnect leaves hints hidden");
            Log("PASS all "+checks+" overlay-presentation policy assertions. No UI, hook, input or game was accessed.");return 0;
        }
        catch(Exception error){Log("FAIL "+error);return 1;}
        finally{File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"overlay-presentation-policy-regression-results.txt"),report.ToArray());}
    }
    private static void Check(bool condition,string line){checks++;if(!condition)throw new InvalidOperationException(line);Log("PASS "+line);}
    private static void Log(string line){report.Add(line);Console.WriteLine(line);}
}
