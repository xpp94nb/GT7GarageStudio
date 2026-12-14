using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using GT7GarageStudio;

// Pure F7 event-buffer tests. No hook installation, desktop key reads,
// synthesized input, key interception or software settings changes.
internal static class HudShortcutHookRegression
{
    private static readonly List<string> report=new List<string>();
    private static int checks;
    private static int Main()
    {
        try
        {
            HudShortcutEdgeBuffer buffer=new HudShortcutEdgeBuffer();
            Check(!buffer.Consume(true),"new F7 buffer has no event");
            MethodInfo process=typeof(HudShortcutEdgeBuffer).GetMethod("Process",BindingFlags.Instance|BindingFlags.NonPublic);
            Check(process.ReturnType==typeof(void) && process.GetParameters().Length==3,"event buffer accepts only message key and foreground with no modifier or suppression result");
            foreach(int key in new int[]{0,0x41,0x48,0x77,0x78,0x79,0x11,0x10,0x21,0x22,0xBC,0xBE})
            {
                buffer.Process(0x100,key,true);buffer.Process(0x101,key,true);
                Check(!buffer.Consume(true),"non-F7 key is ignored and never queues an action: "+key);
            }
            buffer.Process(0x100,0x76,true);buffer.Process(0x101,0x76,true);
            Check(buffer.Consume(true),"a complete short F7 tap survives between polling frames");Check(!buffer.Consume(true),"each tap is consumed exactly once");
            buffer.Process(0x100,0x76,true);buffer.Process(0x100,0x76,true);buffer.Process(0x104,0x76,true);
            Check(buffer.Consume(true) && !buffer.Consume(true),"ordinary and system F7 autorepeats do not duplicate the first edge");
            buffer.Process(0x101,0x76,false);buffer.Process(0x100,0x76,true);Check(buffer.Consume(true),"keyup after foreground loss rearms the next permitted press");buffer.Process(0x101,0x76,true);
            buffer.Process(0x100,0x76,false);Check(!buffer.Consume(true),"F7 starting in another app never queues a HUD action");
            buffer.Process(0x100,0x76,true);Check(!buffer.Consume(true),"switching into the game while F7 is held creates no edge");buffer.Process(0x101,0x76,true);
            buffer.Process(0x100,0x76,true);Check(!buffer.Consume(false) && !buffer.Consume(true),"foreground loss discards a pending shortcut");buffer.Process(0x101,0x76,false);
            buffer.Process(0x104,0x76,true);buffer.Process(0x105,0x76,true);Check(buffer.Consume(true) && !buffer.Consume(true),"system-key down/up supports the same single F7 edge");
            buffer.Process(0x100,0x76,true);buffer.Process(0x101,0x76,true);buffer.Process(0x100,0x76,true);buffer.Process(0x101,0x76,true);
            Check(buffer.Consume(true) && buffer.Consume(true) && !buffer.Consume(true),"two independent fast taps remain two edges");
            buffer.Process(0x100,0x76,true);buffer.Clear();Check(!buffer.Consume(true),"cleanup discards queued actions");
            buffer.Process(0x100,0x76,true);Check(buffer.Consume(true),"cleanup resets held state for a new session");buffer.Clear();
            buffer.Process(0x102,0x76,true);buffer.Process(-1,0x76,true);Check(!buffer.Consume(true),"non-key messages cannot create an action");
            buffer.Process(0x101,0x76,true);buffer.Process(0x105,0x76,true);Check(!buffer.Consume(true),"stray releases never queue shortcuts");
            for(int i=0;i<100;i++){buffer.Process(0x100,0x76,true);buffer.Process(0x101,0x76,true);}int drained=0;while(buffer.Consume(true))drained++;
            Check(drained==100,"independent short taps are retained without frame timing");
            Log("PASS all "+checks+" F7 event-buffer assertions. No hook or desktop input was used.");return 0;
        }
        catch(Exception error){Log("FAIL "+error);return 1;}
        finally{File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"hud-shortcut-hook-regression-results.txt"),report.ToArray());}
    }
    private static void Check(bool condition,string line){checks++;if(!condition)throw new InvalidOperationException(line);Log("PASS "+line);}
    private static void Log(string line){report.Add(line);Console.WriteLine(line);}
}
