using Paway.Model;

namespace FaceRec.Server
{
    public class ViewModelLocator : Paway.Model.ViewModelLocator
    {
        public static ViewModelLocator Default => new ViewModelLocator();
        public MainWindowModel Main => GetModelInstance<MainWindowModel>();
    }
}
