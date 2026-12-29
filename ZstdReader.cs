using System;
using System.IO;
using System.Reflection;
using System.Collections.Generic;

// Load the checksummed managed decoder directly from the executable. No temp DLLs.
internal static class ZstdReader
{
    static readonly Assembly Owner=typeof(ZstdReader).Assembly;
    static readonly Dictionary<string,Assembly> Loaded=new Dictionary<string,Assembly>();
    static readonly Lazy<Type> Decoder=new Lazy<Type>(delegate{
        AppDomain.CurrentDomain.AssemblyResolve+=Resolve;
        return ResourceAssembly("ZstdSharp").GetType("ZstdSharp.DecompressionStream",true);
    });
    static Assembly Resolve(object sender,ResolveEventArgs e)
    {
        string name=new AssemblyName(e.Name).Name;
        switch(name){
            case "System.Buffers": case "System.Memory": case "System.Threading.Tasks.Extensions":
            case "System.Numerics.Vectors": case "System.Runtime.CompilerServices.Unsafe":
            case "ZstdSharp":return ResourceAssembly(name);
            default:return null;
        }
    }
    static Assembly ResourceAssembly(string name)
    {
        lock(Loaded){
            Assembly a;
            if(Loaded.TryGetValue(name,out a))return a;
            using(var s=Owner.GetManifestResourceStream(name+".dll")){
                if(s==null)throw new IOException("Missing decoder resource "+name);
                using(var m=new MemoryStream()){s.CopyTo(m);a=Assembly.Load(m.ToArray());}
            }
            Loaded[name]=a;
            return a;
        }
    }
    public static Stream Open(string path)
    {
        FileStream input=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        try{return new Decoded((Stream)Activator.CreateInstance(Decoder.Value,input,0,true,false));}
        catch(Exception ex){input.Dispose();throw new IOException("Cannot open Zstandard log",ex);}
    }
    sealed class Decoded:Stream
    {
        readonly Stream source;
        internal Decoded(Stream stream){source=stream;}
        public override int Read(byte[] b,int p,int count)
        {
            try{return source.Read(b,p,count);}
            catch(Exception ex){throw new IOException("Invalid Zstandard data",ex);}
        }
        protected override void Dispose(bool disposing){if(disposing)source.Dispose();base.Dispose(disposing);}
        public override bool CanRead{get{return true;}}
        public override bool CanWrite{get{return false;}}
        public override bool CanSeek{get{return false;}}
        public override long Length{get{throw new NotSupportedException();}}
        public override long Position{get{throw new NotSupportedException();}set{throw new NotSupportedException();}}
        public override void SetLength(long length){throw new NotSupportedException();}
        public override void Write(byte[] b,int p,int count){throw new NotSupportedException();}
        public override void Flush(){}
        public override long Seek(long offset,SeekOrigin origin){throw new NotSupportedException();}
    }
}
