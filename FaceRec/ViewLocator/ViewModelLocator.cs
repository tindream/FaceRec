using Paway.Model;
using System.Collections.Generic;

namespace FaceRec
{
    public class ViewModelLocator : Paway.Model.ViewModelLocator
    {
        public static ViewModelLocator Default => new ViewModelLocator();
        public MainWindowModel Main => GetModelInstance<MainWindowModel>();
    }
}
