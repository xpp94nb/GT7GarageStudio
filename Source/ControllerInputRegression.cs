using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using GT7GarageStudio;

// Pure data regression: never calls ControllerInput.Read or XInputGetState.
internal static class ControllerInputRegression
{
    private static readonly List<string> Report=new List<string>();private static int checks;
    private static int Main()
    {
        try
        {
            ControllerInput neutral=new ControllerInput();Check(!neutral.Connected && neutral.Shoulders==0 && neutral.MoveX==0 && neutral.MoveY==0 && neutral.LookX==0 && neutral.LookY==0 && neutral.Vertical==0,"disconnected default input is neutral");
            ControllerInput centered=ControllerInput.FromRaw(0,0,0,0,0,0,0);Check(centered.Connected && centered.MoveX==0 && centered.LookY==0 && centered.Vertical==0,"connected centered input remains neutral");
            ControllerInput shoulders=ControllerInput.FromRaw(0xFFFF,0,0,0,0,0,0);Check(shoulders.Shoulders==0x300,"only L1/R1 shoulder bits pass through");
            Check(ControllerInput.FromRaw(0x100,0,0,0,0,0,0).Shoulders==0x100 && ControllerInput.FromRaw(0x200,0,0,0,0,0,0).Shoulders==0x200,"left and right shoulder identities remain independent");
            Check(ControllerInput.FromRaw(0,30,30,0,0,0,0).Vertical==0,"trigger values at dead-zone boundary remain neutral");
            Near(ControllerInput.FromRaw(0,0,31,0,0,0,0).Vertical,1f/225,"right trigger just past dead zone moves upward");
            Near(ControllerInput.FromRaw(0,31,0,0,0,0,0).Vertical,-1f/225,"left trigger just past dead zone moves downward");
            Near(ControllerInput.FromRaw(0,0,255,0,0,0,0).Vertical,1,"full right trigger reaches upward limit");
            Near(ControllerInput.FromRaw(0,255,0,0,0,0,0).Vertical,-1,"full left trigger reaches downward limit");
            Near(ControllerInput.FromRaw(0,255,255,0,0,0,0).Vertical,0,"equal full triggers cancel vertical motion");
            float x,y;ControllerInput.Normalize(4915,0,out x,out y);Check(x==0 && y==0,"radial dead zone suppresses axis input below fifteen percent");
            ControllerInput.Normalize(4916,0,out x,out y);Check(x>0 && x<.001 && y==0,"axis input just beyond dead zone responds smoothly");
            ControllerInput.Normalize(-32768,0,out x,out y);Near(x,-1,"negative axis endpoint reaches exact full scale");
            ControllerInput.Normalize(16384,0,out x,out y);Near(x,(float)Math.Pow(.35/.85,1.3),"half-scale axis follows source response curve");
            ControllerInput diagonal=ControllerInput.FromRaw(0,0,0,32767,32767,-32768,-32768);
            Near((float)Math.Sqrt(diagonal.MoveX*diagonal.MoveX+diagonal.MoveY*diagonal.MoveY),1,"positive diagonal preserves radial unit length");
            Near((float)Math.Sqrt(diagonal.LookX*diagonal.LookX+diagonal.LookY*diagonal.LookY),1,"negative diagonal preserves radial unit length");
            Check(diagonal.MoveX>0 && diagonal.MoveY>0 && diagonal.LookX<0 && diagonal.LookY<0,"left move and right look sticks retain independent directions");
            short[] samples={-32768,-24576,-16384,-4916,-4915,0,4915,4916,16384,24576,32767};
            foreach(short rawX in samples)foreach(short rawY in samples)
            {
                ControllerInput.Normalize(rawX,rawY,out x,out y);float length=(float)Math.Sqrt(x*x+y*y);
                Check(!Single.IsNaN(x) && !Single.IsInfinity(x) && !Single.IsNaN(y) && !Single.IsInfinity(y) && length<=1.00001F,"finite bounded radial output for "+rawX+","+rawY);
                Check((rawX==0?x==0:x==0||Math.Sign(x)==Math.Sign(rawX)) && (rawY==0?y==0:y==0||Math.Sign(y)==Math.Sign(rawY)),"normalization preserves direction for "+rawX+","+rawY);
            }
            Type native=typeof(ControllerInput).GetNestedType("XInputState",BindingFlags.NonPublic);Check(native!=null && Marshal.SizeOf(native)==16,"native XInput state has exact sixteen-byte ABI layout");
            string[] names={"Packet","Buttons","LeftTrigger","RightTrigger","LeftX","LeftY","RightX","RightY"};int[] offsets={0,4,6,7,8,10,12,14};
            for(int i=0;i<names.Length;i++)Check(Marshal.OffsetOf(native,names[i]).ToInt32()==offsets[i],"native field offset matches XInput ABI: "+names[i]);
            Log("PASS all "+checks+" controller-input assertions. No controller hardware or native input API was accessed.");return 0;
        }
        catch(Exception error){Log("FAIL "+error);return 1;}
        finally{File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"controller-input-regression-results.txt"),Report.ToArray());}
    }
    private static void Near(float actual,float expected,string message){Check(Math.Abs(actual-expected)<.00001F,message);}
    private static void Check(bool condition,string message){checks++;if(!condition)throw new InvalidOperationException(message);Log("PASS "+message);}
    private static void Log(string message){Report.Add(message);Console.WriteLine(message);}
}
