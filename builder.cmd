@echo off
title builder
echo ---------------version-----------------------------------------------------
@GitVersion.exe
@echo ---------------build server-----------------------------------------------------
@devenv FaceRec.sln /Rebuild release
@echo --------------------------------------------------------------------------- 
@IF "%1" == "" @PAUSE