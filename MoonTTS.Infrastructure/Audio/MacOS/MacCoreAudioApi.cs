using System.Runtime.InteropServices;

namespace MoonTTS.Infrastructure.Audio;

/* File Structure:
        - Constants
        - Structs (AudioObjectPropertyAddress, AudioStreamBasicDescription, AudioBuffer, AudioQueueBuffer, CFRange)
        - CoreAudio [LibraryImport] bindings
        - AudioToolbox AudioQueue [LibraryImport] bindings
        - CoreFoundation [LibraryImport] bindings
        - CFStringToString(IntPtr cfString) : string?
        - StringToCFString(string str) : IntPtr
*/

/* Zero-reflection Native AOT P/Invoke bindings for macOS CoreAudio, AudioToolbox AudioQueue, and CoreFoundation */
internal static unsafe partial class MacCoreAudioApi
{
    private const string CoreAudioLib = "/System/Library/Frameworks/CoreAudio.framework/CoreAudio";
    private const string AudioToolboxLib = "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox";
    private const string CoreFoundationLib = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    /* Constants */
    public const uint kAudioObjectSystemObject = 1;
    public const uint kAudioHardwarePropertyDevices = 0x64657623; /* dev# */
    public const uint kAudioObjectPropertyScopeGlobal = 0x676c6f62; /* glob */
    public const uint kAudioObjectPropertyScopeOutput = 0x6f757470; /* outp */
    public const uint kAudioObjectPropertyElementMain = 0;

    public const uint kAudioDevicePropertyDeviceNameCFString = 0x6c6e616d; /* lnam */
    public const uint kAudioDevicePropertyDeviceUID = 0x75696420; /* uid */
    public const uint kAudioDevicePropertyStreamConfiguration = 0x736c7074; /* slpt */

    public const uint kAudioFormatLinearPCM = 0x6c70636d; /* lpcm */
    public const uint kAudioFormatFlagIsSignedInteger = 4;
    public const uint kAudioFormatFlagIsPacked = 8;

    public const uint kAudioQueueProperty_CurrentDevice = 0x61716364; /* aqcd */

    /* Structs */

    [StructLayout(LayoutKind.Sequential)]
    public struct AudioObjectPropertyAddress
    {
        public uint mSelector;
        public uint mScope;
        public uint mElement;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AudioStreamBasicDescription
    {
        public double mSampleRate;
        public uint mFormatID;
        public uint mFormatFlags;
        public uint mBytesPerPacket;
        public uint mFramesPerPacket;
        public uint mBytesPerFrame;
        public uint mChannelsPerFrame;
        public uint mBitsPerChannel;
        public uint mReserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AudioBuffer
    {
        public uint mNumberChannels;
        public uint mDataByteSize;
        public IntPtr mData;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AudioQueueBuffer
    {
        public uint mAudioDataBytesCapacity;
        public IntPtr mAudioData;
        public uint mAudioDataByteSize;
        public IntPtr mUserData;
        public uint mPacketDescriptionCapacity;
        public IntPtr mPacketDescriptions;
        public uint mPacketDescriptionCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct CFRange
    {
        public nint Location;
        public nint Length;
    }

    /* CoreAudio [LibraryImport] bindings */

    [LibraryImport(CoreAudioLib)]
    public static partial int AudioObjectGetPropertyDataSize(
        uint inObjectID,
        ref AudioObjectPropertyAddress inAddress,
        uint inQualifierDataSize,
        IntPtr inQualifierData,
        out uint outDataSize);

    [LibraryImport(CoreAudioLib)]
    public static partial int AudioObjectGetPropertyData(
        uint inObjectID,
        ref AudioObjectPropertyAddress inAddress,
        uint inQualifierDataSize,
        IntPtr inQualifierData,
        ref uint ioDataSize,
        IntPtr outData);

    [LibraryImport(CoreAudioLib, EntryPoint = "AudioObjectGetPropertyData")]
    public static partial int AudioObjectGetPropertyDataPtr(
        uint inObjectID,
        ref AudioObjectPropertyAddress inAddress,
        uint inQualifierDataSize,
        IntPtr inQualifierData,
        ref uint ioDataSize,
        out IntPtr outData);

    /* AudioToolbox AudioQueue [LibraryImport] bindings */

    [LibraryImport(AudioToolboxLib)]
    public static partial int AudioQueueNewOutput(
        ref AudioStreamBasicDescription inFormat,
        delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, void> inCallBackProc,
        IntPtr inUserData,
        IntPtr inCallbackRunLoop,
        IntPtr inCallbackRunLoopMode,
        uint inFlags,
        out IntPtr outAQ);

    [LibraryImport(AudioToolboxLib)]
    public static partial int AudioQueueAllocateBuffer(IntPtr inAQ, uint inBufferByteSize, out IntPtr outBuffer);

    [LibraryImport(AudioToolboxLib)]
    public static partial int AudioQueueEnqueueBuffer(
        IntPtr inAQ,
        IntPtr inBuffer,
        uint inNumPacketDescs,
        IntPtr inPacketDescs);

    [LibraryImport(AudioToolboxLib)]
    public static partial int AudioQueueStart(IntPtr inAQ, IntPtr inStartTime);

    [LibraryImport(AudioToolboxLib)]
    public static partial int AudioQueuePause(IntPtr inAQ);

    [LibraryImport(AudioToolboxLib)]
    public static partial int AudioQueueStop(IntPtr inAQ, [MarshalAs(UnmanagedType.U1)] bool inImmediate);

    [LibraryImport(AudioToolboxLib)]
    public static partial int AudioQueueDispose(IntPtr inAQ, [MarshalAs(UnmanagedType.U1)] bool inImmediate);

    [LibraryImport(AudioToolboxLib)]
    public static partial int AudioQueueSetProperty(IntPtr inAQ, uint inParamID, ref IntPtr inPropertyData, uint inDatasize);

    /* CoreFoundation [LibraryImport] bindings */

    [LibraryImport(CoreFoundationLib)]
    public static partial nint CFStringGetLength(IntPtr theString);

    [LibraryImport(CoreFoundationLib)]
    public static partial void CFStringGetCharacters(IntPtr theString, CFRange range, char* buffer);

    [LibraryImport(CoreFoundationLib)]
    public static partial IntPtr CFStringCreateWithCharacters(IntPtr alloc, char* chars, nint numChars);

    [LibraryImport(CoreFoundationLib)]
    public static partial void CFRelease(IntPtr cf);

    /* Converts a CFStringRef to a managed string and releases the CoreFoundation object */
    public static string? CFStringToString(IntPtr cfString)
    {
        if (cfString == IntPtr.Zero)
            return null;

        try
        {
            nint len = CFStringGetLength(cfString);
            if (len <= 0)
                return string.Empty;

            if (len <= 256)
            {
                char* stackBuf = stackalloc char[(int)len];
                CFStringGetCharacters(cfString, new CFRange { Location = 0, Length = len }, stackBuf);
                return new string(stackBuf, 0, (int)len);
            }

            char[] buffer = new char[len];
            fixed (char* ptr = buffer)
            {
                CFStringGetCharacters(cfString, new CFRange { Location = 0, Length = len }, ptr);
            }
            return new string(buffer);
        }
        finally
        {
            CFRelease(cfString);
        }
    }

    /* Allocates a CoreFoundation CFStringRef from a managed UTF-16 string */
    public static IntPtr StringToCFString(string str)
    {
        fixed (char* ptr = str)
        {
            return CFStringCreateWithCharacters(IntPtr.Zero, ptr, str.Length);
        }
    }
}
