using System.Runtime.InteropServices;

namespace ElectronicaLab.Infrastructure.Instruments.Visa;

/// <summary>
/// P/Invoke mínimo a la biblioteca VISA de la IVI Foundation (<c>visa64.dll</c>, la instala NI-VISA, Keysight IO Libraries
/// o TekVISA). Firmas según <c>visa.h</c> (VPP-4.3.2): ViSession/ViFindList/ViAttr = uint, ViStatus = int y, en procesos de
/// 64 bits, ViAttrState = ulong. Ver ADR 0008.
/// </summary>
internal static partial class VisaNative
{
    /// <summary>Operación correcta.</summary>
    public const int Success = 0;

    /// <summary>Lectura correcta pero el búfer se llenó: hay más datos (VI_SUCCESS_MAX_CNT).</summary>
    public const int SuccessMaxCount = 0x3FFF0006;

    /// <summary>Tiempo de espera agotado (VI_ERROR_TMO).</summary>
    public const int ErrorTimeout = unchecked((int)0xBFFF0015);

    /// <summary>Recurso no encontrado (VI_ERROR_RSRC_NFOUND).</summary>
    public const int ErrorResourceNotFound = unchecked((int)0xBFFF0011);

    /// <summary>Atributo de tiempo de espera en ms (VI_ATTR_TMO_VALUE).</summary>
    public const uint AttrTimeoutValue = 0x3FFF001A;

    /// <summary>Tamaño de búfer de <c>viFindRsrc</c>/<c>viStatusDesc</c> (VI_FIND_BUFLEN).</summary>
    public const int DescriptionLength = 256;

    private const string Library = "visa64.dll";

    [LibraryImport(Library, EntryPoint = "viOpenDefaultRM")]
    internal static partial int OpenDefaultRM(out uint session);

    [LibraryImport(Library, EntryPoint = "viFindRsrc", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int FindRsrc(uint session, string expression, out uint findList, out uint count, [Out] byte[] description);

    [LibraryImport(Library, EntryPoint = "viFindNext")]
    internal static partial int FindNext(uint findList, [Out] byte[] description);

    [LibraryImport(Library, EntryPoint = "viOpen", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int Open(uint session, string resourceName, uint accessMode, uint openTimeout, out uint instrument);

    [LibraryImport(Library, EntryPoint = "viClose")]
    internal static partial int Close(uint visaObject);

    [LibraryImport(Library, EntryPoint = "viWrite")]
    internal static partial int Write(uint instrument, byte[] buffer, uint count, out uint written);

    [LibraryImport(Library, EntryPoint = "viRead")]
    internal static partial int Read(uint instrument, [Out] byte[] buffer, uint count, out uint read);

    [LibraryImport(Library, EntryPoint = "viSetAttribute")]
    internal static partial int SetAttribute(uint visaObject, uint attribute, ulong value);

    [LibraryImport(Library, EntryPoint = "viClear")]
    internal static partial int Clear(uint instrument);

    [LibraryImport(Library, EntryPoint = "viStatusDesc")]
    internal static partial int StatusDesc(uint visaObject, int status, [Out] byte[] description);

    /// <summary>Convierte un búfer C terminado en cero a texto.</summary>
    /// <param name="buffer">Búfer.</param>
    /// <returns>Texto.</returns>
    internal static string FromCString(byte[] buffer)
    {
        int length = Array.IndexOf(buffer, (byte)0);
        return System.Text.Encoding.ASCII.GetString(buffer, 0, length < 0 ? buffer.Length : length);
    }
}
