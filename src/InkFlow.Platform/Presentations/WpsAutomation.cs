using System.Runtime.InteropServices;

namespace InkFlow.Platform.Presentations;

// Narrow dispatch projections of the WPS Presentation 3.0 type library (wppapi.dll).
// Use DISPIDs, not partial vtables. No installed Office PIA or WPS add-in is needed.
internal static class WpsAutomation
{
    [ComImport, Guid("91493442-5A91-11CF-8700-00AA0060263B"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    internal interface IApplication
    {
        [DispId(2006)] IShowWindows SlideShowWindows { get; }
    }

    [ComImport, Guid("91493456-5A91-11CF-8700-00AA0060263B"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    internal interface IShowWindows
    {
        [DispId(11)] int Count { get; }
        [DispId(0)] IShowWindow Item(int index);
    }

    [ComImport, Guid("91493453-5A91-11CF-8700-00AA0060263B"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    internal interface IShowWindow
    {
        [DispId(2003)] IShowView View { get; }
        [DispId(2004)] IPresentation Presentation { get; }
        [DispId(2005)] int IsFullScreen { get; }
        [DispId(2010)] int HWND { get; }
    }

    [ComImport, Guid("91493459-5A91-11CF-8700-00AA0060263B"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    internal interface IShowView
    {
        [DispId(2004)] ISlide Slide { get; }
        [DispId(2019)] void Next();
        [DispId(2020)] void Previous();
        [DispId(2025)] void Exit();
    }

    [ComImport, Guid("9149349D-5A91-11CF-8700-00AA0060263B"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    internal interface IPresentation
    {
        [DispId(2001)] IApplication Application { get; }
        [DispId(2011)] ISlides Slides { get; }
        [DispId(2024)] string FullName { get; }
        [DispId(2025)] string Name { get; }
    }

    [ComImport, Guid("91493469-5A91-11CF-8700-00AA0060263B"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    internal interface ISlides
    {
        [DispId(11)] int Count { get; }
    }

    [ComImport, Guid("9149346A-5A91-11CF-8700-00AA0060263B"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    internal interface ISlide
    {
        [DispId(2009)] int SlideID { get; }
        [DispId(2018)] int SlideIndex { get; }
    }
}
