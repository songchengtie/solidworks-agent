// Only bootstrap the managed batch in this macro's process. No model operations here.
#using <System.dll>
using namespace System;
using namespace System::IO;
using namespace System::Reflection;
using namespace System::Runtime::InteropServices;

extern "C" __declspec(dllexport) int __stdcall RunSwJob(void* app) {
    try {
        if (!app || String::IsNullOrWhiteSpace(Environment::GetEnvironmentVariable("SWJOB_ATTEMPT"))) return 1;
        auto here = Path::GetDirectoryName(Assembly::GetExecutingAssembly()->Location);
        auto core = Assembly::LoadFrom(Path::Combine(here, "SwJob.Core.dll"));
        auto type = core->GetType("SwJob.Worker", true);
        auto worker = Activator::CreateInstance(type);
        auto args = gcnew array<Object^>(1);
        args[0] = Marshal::GetObjectForIUnknown(IntPtr(app));
        type->GetMethod("Execute")->Invoke(worker, args);
        return 0;
    } catch (Exception^ error) {
        try {
            File::WriteAllText(Path::Combine(Environment::GetEnvironmentVariable("SWJOB_ATTEMPT"),
                "adapter-error.txt"), error->ToString());
        } catch (Exception^) {}
        return 2;
    }
}
