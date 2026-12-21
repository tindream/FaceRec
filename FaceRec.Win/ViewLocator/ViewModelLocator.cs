using Paway.Model;
using System.Collections.Generic;

using FaceRec.Core;

namespace FaceRec.Win
{
    public class ViewModelLocator : Paway.Model.ViewModelLocator
    {
        public static ViewModelLocator Default => new ViewModelLocator();
        public MainWindowModel Main => GetModelInstance<MainWindowModel>();
    }
}
