using System;
using System.Collections.Generic;
using System.IO;
using GT7GarageStudio;

// Synthetic key states and clock only; never reads or injects desktop input.
internal static class KeyboardShortcutRegression
{
    private static int checks;private static readonly List<string> Report=new List<string>();
    private static int Main()
    {
        try
        {
            KeyRepeat repeat=new KeyRepeat();Check(!repeat.Pulse(false,0),"released key does not pulse");Check(repeat.Pulse(true,0),"first key-down pulses immediately");
            Check(!repeat.Pulse(true,0) && !repeat.Pulse(true,.399),"held key waits four hundred milliseconds before first repeat");
            Check(repeat.Pulse(true,.4),"held key repeats at four hundred milliseconds");
            Check(!repeat.Pulse(true,.45),"held key does not repeat before the next one hundred milliseconds");
            Check(repeat.Pulse(true,.501),"held key repeats after another one hundred milliseconds");
            Check(!repeat.Pulse(true,.501),"one sample cannot emit multiple pulses");
            Check(repeat.Pulse(true,2),"a delayed sample emits one repeat without blocking");Check(!repeat.Pulse(true,2),"a delayed sample cannot cause a same-time burst");
            Check(!repeat.Pulse(false,2.01) && repeat.Pulse(true,2.02),"release then press rearms immediate adjustment");
            repeat.Reset();Check(repeat.Pulse(true,2.03),"foreground-loss reset rearms a still-held key on return");
            repeat.Reset();Check(repeat.Pulse(true,0) && !repeat.Pulse(true,.1),"reset removes an old repeat deadline for a fresh clock sequence");
            KeyRepeat other=new KeyRepeat();Check(other.Pulse(true,.2),"another adjustment key has its own immediate pulse");
            Check(!other.Pulse(true,.5) && repeat.Pulse(true,.5),"independent keys retain independent repeat deadlines");
            Check(other.Pulse(true,.601),"second key reaches its own repeat delay independently");
            Log("PASS all "+checks+" keyboard-repeat assertions. No desktop key state was read or injected.");return 0;
        }
        catch(Exception error){Log("FAIL "+error);return 1;}
        finally{File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"keyboard-shortcut-regression-results.txt"),Report.ToArray());}
    }
    private static void Check(bool condition,string message){checks++;if(!condition)throw new InvalidOperationException(message);Log("PASS "+message);}
    private static void Log(string message){Report.Add(message);Console.WriteLine(message);}
}
