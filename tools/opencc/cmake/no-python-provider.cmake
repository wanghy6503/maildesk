# OpenCC 的 data/CMakeLists.txt 以 find_package(Python3 REQUIRED) 取得 Python，
# 只用來產生 TSCharactersExt、STPhrases_GeneratedFromRegionalPhrases 等字典。
# 這台開發機不執行 Python，因此以相依提供者攔截這一次搜尋：宣告已找到，
# 但把直譯器指向一個不存在的路徑。建置時只建 libopencc、opencc、opencc_dict
# 三個目標（不建 Dictionaries 目標），字典改由 gen-dicts.mjs 與 opencc_dict 產生，
# 所以這個假路徑永遠不會被執行；若誤建 Dictionaries 目標，會因找不到檔案而失敗。
macro(maildesk_no_python_provider method package_name)
  if("${package_name}" STREQUAL "Python3")
    set(Python3_FOUND TRUE)
    set(Python3_Interpreter_FOUND TRUE)
    set(Python3_EXECUTABLE "${CMAKE_BINARY_DIR}/python-is-not-used-in-this-build.exe")
  endif()
endmacro()

cmake_language(
  SET_DEPENDENCY_PROVIDER maildesk_no_python_provider
  SUPPORTED_METHODS FIND_PACKAGE
)
