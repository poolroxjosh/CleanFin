using Whisper.net;
using Whisper.net.LibraryLoader;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
namespace CleanFin.SpeechEngine;
public sealed class Engine : IDisposable
{
    private static IntPtr openMpHandle;
    private static void PrepareLinuxDependencies(string root)
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return;
        // Keep the handle alive for the lifetime of the optional engine.
        if (openMpHandle == IntPtr.Zero)
            openMpHandle = NativeLibrary.Load(Path.Combine(root,"support","linux-x64","libgomp.so.1"));
    }
    private readonly WhisperFactory factory;
    private WhisperProcessor CreateProcessor() => factory.CreateBuilder().WithLanguage("en").WithThreads(Math.Clamp(Environment.ProcessorCount/2,1,4)).WithNoContext().WithTokenTimestamps().SplitOnWord().WithMaxSegmentLength(1).Build();
    public Engine(string model,string root)
    {
        PrepareLinuxDependencies(root);
        RuntimeOptions.LibraryPath=Path.Combine(root,"anchor");
        RuntimeOptions.RuntimeLibraryOrder=[RuntimeLibrary.Cpu,RuntimeLibrary.CpuNoAvx];
        try { factory=WhisperFactory.FromPath(model); }
        catch(Exception ex)
        {
            var details=new List<string>();
            if(OperatingSystem.IsLinux())
            {
                var arch=RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
                foreach(var dir in new[]{Path.Combine(root,"runtimes","linux-"+arch),Path.Combine(root,"runtimes","noavx","linux-"+arch)})
                {
                    if(!Directory.Exists(dir)){details.Add("Missing "+dir);continue;}
                    foreach(var name in new[]{"libggml-base-whisper.so","libggml-cpu-whisper.so","libggml-whisper.so","libwhisper.so"})
                    {
                        var path=Path.Combine(dir,name);
                        if(!File.Exists(path)){details.Add("Missing "+path);continue;}
                        try{var handle=NativeLibrary.Load(path);NativeLibrary.Free(handle);}
                        catch(Exception error){details.Add(error.Message);}
                    }
                }
            }
            throw new InvalidOperationException(ex.Message+" | "+string.Join(" | ",details));
        }
        try{using var probe=CreateProcessor();}
        catch{factory.Dispose();throw;}
    }
    public async Task<List<(string Text,long Start,long End)>> Recognize(string path,CancellationToken ct)
    {
        using var processor=CreateProcessor();
        var words=new List<(string,long,long)>();
        await using var audio=File.OpenRead(path);
        await foreach(var segment in processor.ProcessAsync(audio,ct))
        {
            var word=Regex.Replace(segment.Text.Trim().ToLowerInvariant(),@"^[^\p{L}\p{N}]+|[^\p{L}\p{N}]+$","");
            // Only accept single lexical words as precise estimates; never invent sub-word timings.
            if(Regex.IsMatch(word,@"^[\p{L}\p{N}]+$"))
                words.Add((word,(long)segment.Start.TotalMilliseconds,(long)segment.End.TotalMilliseconds));
            else words.Add(("",(long)segment.Start.TotalMilliseconds,(long)segment.End.TotalMilliseconds));
        }
        return words;
    }
    public void Dispose(){factory.Dispose();}
}